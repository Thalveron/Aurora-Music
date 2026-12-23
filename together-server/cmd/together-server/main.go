package main

import (
	"context"
	"errors"
	"log"
	"net/http"
	"os"
	"os/signal"
	"syscall"
	"time"

	"github.com/aurora-music/together-server/internal/config"
	"github.com/aurora-music/together-server/internal/room"
	"github.com/aurora-music/together-server/internal/security"
	"github.com/aurora-music/together-server/internal/server"
	"github.com/aurora-music/together-server/internal/subsonic"
)

func main() {
	cfg := config.LoadFromEnv()

	if cfg.SubsonicBaseURL == "" {
		log.Printf("[WARN] SUBSONIC_BASE_URL is empty; authenticated login and guest media proxy will fail until configured")
	}

	var guestCreds *subsonic.Credentials
	if cfg.GuestProxyUser != "" && (cfg.GuestProxyPass != "" || (cfg.GuestProxyToken != "" && cfg.GuestProxySalt != "")) {
		guestCreds = &subsonic.Credentials{
			Username: cfg.GuestProxyUser,
			Password: cfg.GuestProxyPass,
			Token:    cfg.GuestProxyToken,
			Salt:     cfg.GuestProxySalt,
		}
	}

	subClient := subsonic.NewClient(
		cfg.SubsonicBaseURL,
		cfg.SubsonicClientName,
		cfg.SubsonicAPIVersion,
		guestCreds,
		cfg.SubsonicTimeout,
		cfg.ProxyStreamTimeout,
	)

	signer := security.NewMediaSigner(cfg.HMACSecret)
	roomMgr := room.NewManager(room.ManagerOptions{
		Signer:            signer,
		SignedURLTTL:      cfg.SignedURLTTL,
		DefaultMaxMembers: cfg.DefaultMaxMembers,
		MaxAllowedMembers: cfg.MaxAllowedMembers,
		MaxRooms:          cfg.MaxRooms,
		BasePath:          cfg.BasePath,
		PublicURL:         cfg.PublicURL,
	})

	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	roomMgr.StartReaper(ctx)

	srvHandler := server.New(cfg, roomMgr, subClient, subClient, signer)
	httpSrv := &http.Server{
		Addr:              cfg.ListenAddr,
		Handler:           srvHandler,
		ReadHeaderTimeout: 10 * time.Second,
		IdleTimeout:       120 * time.Second,
	}

	go func() {
		log.Printf("[INFO] Aurora Together server listening on %s (basePath=%q, guestProxyAccount=%v)",
			cfg.ListenAddr, cfg.BasePath, subClient.HasGuestProxyAccount())
		if err := httpSrv.ListenAndServe(); err != nil && !errors.Is(err, http.ErrServerClosed) {
			log.Fatalf("[FATAL] HTTP server failed: %v", err)
		}
	}()

	<-ctx.Done()
	log.Printf("[INFO] Shutting down Aurora Together server...")
	shutdownCtx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	if err := httpSrv.Shutdown(shutdownCtx); err != nil {
		log.Printf("[ERROR] Graceful shutdown error: %v", err)
	}
}
