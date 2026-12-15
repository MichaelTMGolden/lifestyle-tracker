package main

import (
	"context"
	"database/sql"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"path/filepath"
	"testing"
	"time"
)

func timeNowUnix() int64 { return time.Now().UTC().Unix() }

func TestResolveDatabaseConvertsNpgsqlAndPostgresUrls(t *testing.T) {
	t.Setenv("WHATSAPP_SQLITE_PATH", "")
	t.Setenv("WHATSAPP_DATABASE_URL", "")
	t.Setenv("ConnectionStrings__Postgres", "Host=db.internal;Port=5432;Database=personal_dashboard;Username=dashboard;Password=secret;SSL Mode=Require")

	dialect, dsn, err := resolveDatabase()
	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}
	if dialect != "pgx" {
		t.Fatalf("expected pgx dialect, got %s", dialect)
	}
	if dsn != "postgres://dashboard:secret@db.internal:5432/personal_dashboard?sslmode=require" {
		t.Fatalf("unexpected converted DSN: %s", dsn)
	}
}

func TestBufferAndAuthEndpoints(t *testing.T) {
	dbPath := filepath.Join(t.TempDir(), "test.db")
	sqlDB, err := sql.Open("sqlite", "file:"+dbPath+"?_pragma=foreign_keys(1)")
	if err != nil {
		t.Fatalf("open sqlite: %v", err)
	}
	defer sqlDB.Close()

	ctx := context.Background()
	if err := initBufferSchema(ctx, sqlDB, "sqlite"); err != nil {
		t.Fatalf("init schema: %v", err)
	}

	srv := &sidecarServer{
		db:           sqlDB,
		dialect:      "sqlite",
		token:        "secret-token",
		pairingState: "idle",
	}

	nowUnix := int64(1893456000) // or current clock relative
	_ = nowUnix
	ts := timeNowUnix()
	srv.insertBuffered("353870001@s.whatsapp.net:MSG1", "353870001@s.whatsapp.net", "Sarah", "353870001@s.whatsapp.net", "Sarah", false, false, "", "Are we still on for Friday?", ts-120)
	srv.insertBuffered("353870001@s.whatsapp.net:MSG2", "353870001@s.whatsapp.net", "Sarah", "me", "You", true, false, "", "Let me check my calendar", ts-60)

	// Unauthenticated call must return 401
	unauthReq := httptest.NewRequest(http.MethodGet, "/messages?after_seq=0", nil)
	unauthRec := httptest.NewRecorder()
	srv.requireAuth(srv.handleMessages)(unauthRec, unauthReq)
	if unauthRec.Code != http.StatusUnauthorized {
		t.Fatalf("expected 401, got %d", unauthRec.Code)
	}

	// Authenticated call must return both buffered messages
	authReq := httptest.NewRequest(http.MethodGet, "/messages?after_seq=0&limit=10", nil)
	authReq.Header.Set("X-Sidecar-Token", "secret-token")
	authRec := httptest.NewRecorder()
	srv.requireAuth(srv.handleMessages)(authRec, authReq)
	if authRec.Code != http.StatusOK {
		t.Fatalf("expected 200, got %d", authRec.Code)
	}

	var resp struct {
		Messages []bufferedMessage `json:"messages"`
		NextSeq  int64             `json:"nextSeq"`
		HasMore  bool              `json:"hasMore"`
	}
	if err := json.Unmarshal(authRec.Body.Bytes(), &resp); err != nil {
		t.Fatalf("json unmarshal: %v", err)
	}
	if len(resp.Messages) != 2 || resp.NextSeq != 2 || resp.HasMore {
		t.Fatalf("unexpected messages payload: %+v", resp)
	}
	if resp.Messages[0].SenderName != "Sarah" || !resp.Messages[1].IsFromMe {
		t.Fatalf("unexpected sender metadata: %+v", resp.Messages)
	}
}
