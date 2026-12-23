# syntax=docker/dockerfile:1

FROM golang:1.24-alpine AS builder

WORKDIR /src
COPY go.mod go.sum ./
RUN go mod download

COPY cmd ./cmd
COPY internal ./internal

RUN CGO_ENABLED=0 GOOS=linux go build -trimpath -ldflags="-s -w" -o /out/together-server ./cmd/together-server

FROM alpine:3.21

RUN apk add --no-cache ca-certificates tzdata \
    && adduser -D -H -u 10001 together

WORKDIR /app
COPY --from=builder /out/together-server /app/together-server

ENV TOGETHER_LISTEN_ADDR=0.0.0.0:8787 \
    GOMEMLIMIT=40MiB \
    GOGC=50

EXPOSE 8787
USER together

HEALTHCHECK --interval=30s --timeout=3s --start-period=5s --retries=3 \
    CMD wget -qO- "http://127.0.0.1:8787${TOGETHER_BASE_PATH}/healthz" >/dev/null 2>&1 || exit 1

ENTRYPOINT ["/app/together-server"]
