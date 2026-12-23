package security

import (
	"sync"
	"time"
)

const defaultMaxFailureEntries = 4096

// FailureLimiter limits repeated failed join attempts per IP address
// to mitigate brute-forcing of 6-character invite codes or invite tokens.
type FailureLimiter struct {
	mu          sync.Mutex
	limit       int
	window      time.Duration
	maxEntries  int
	failures    map[string][]time.Time
	lastCleanup time.Time
	nowFunc     func() time.Time
}

func NewFailureLimiter(limit int, window time.Duration) *FailureLimiter {
	return &FailureLimiter{
		limit:       limit,
		window:      window,
		maxEntries:  defaultMaxFailureEntries,
		failures:    make(map[string][]time.Time),
		lastCleanup: time.Now(),
		nowFunc:     time.Now,
	}
}

// Allow reports whether the given IP is currently below the failure threshold.
func (l *FailureLimiter) Allow(ip string) bool {
	l.mu.Lock()
	defer l.mu.Unlock()

	now := l.nowFunc()
	l.maybeCleanupLocked(now)
	kept := l.pruneLocked(ip, now)
	return len(kept) < l.limit
}

// RecordFailure records a failed attempt for the given IP.
func (l *FailureLimiter) RecordFailure(ip string) {
	l.mu.Lock()
	defer l.mu.Unlock()

	now := l.nowFunc()
	l.maybeCleanupLocked(now)
	kept := l.pruneLocked(ip, now)
	if len(kept) == 0 && l.maxEntries > 0 && len(l.failures) >= l.maxEntries {
		l.cleanupAllLocked(now)
		if len(l.failures) >= l.maxEntries {
			l.evictOldestLocked()
		}
	}
	l.failures[ip] = append(kept, now)
}

func (l *FailureLimiter) pruneLocked(ip string, now time.Time) []time.Time {
	cutoff := now.Add(-l.window)
	ts := l.failures[ip]
	if len(ts) == 0 {
		return nil
	}
	idx := 0
	for idx < len(ts) && ts[idx].Before(cutoff) {
		idx++
	}
	if idx == len(ts) {
		delete(l.failures, ip)
		return nil
	}
	kept := ts[idx:]
	l.failures[ip] = kept
	return kept
}

func (l *FailureLimiter) maybeCleanupLocked(now time.Time) {
	if now.Sub(l.lastCleanup) < l.window {
		return
	}
	l.cleanupAllLocked(now)
}

func (l *FailureLimiter) cleanupAllLocked(now time.Time) {
	l.lastCleanup = now
	cutoff := now.Add(-l.window)
	for ip, ts := range l.failures {
		idx := 0
		for idx < len(ts) && ts[idx].Before(cutoff) {
			idx++
		}
		if idx == len(ts) {
			delete(l.failures, ip)
		} else {
			l.failures[ip] = ts[idx:]
		}
	}
}

func (l *FailureLimiter) evictOldestLocked() {
	var oldestIP string
	var oldestTime time.Time
	for ip, ts := range l.failures {
		if len(ts) == 0 {
			delete(l.failures, ip)
			return
		}
		last := ts[len(ts)-1]
		if oldestIP == "" || last.Before(oldestTime) {
			oldestIP = ip
			oldestTime = last
		}
	}
	if oldestIP != "" {
		delete(l.failures, oldestIP)
	}
}
