package main

import (
	"context"
	"crypto/subtle"
	"database/sql"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"log"
	"net/http"
	"net/url"
	"os"
	"os/signal"
	"regexp"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"

	_ "github.com/jackc/pgx/v5/stdlib"
	qrcode "github.com/skip2/go-qrcode"
	"go.mau.fi/whatsmeow"
	"go.mau.fi/whatsmeow/proto/waE2E"
	"go.mau.fi/whatsmeow/store"
	"go.mau.fi/whatsmeow/store/sqlstore"
	"go.mau.fi/whatsmeow/types"
	"go.mau.fi/whatsmeow/types/events"
	waLog "go.mau.fi/whatsmeow/util/log"
	"google.golang.org/protobuf/proto"
	_ "modernc.org/sqlite"
)

type sidecarServer struct {
	mu           sync.RWMutex
	db           *sql.DB
	dialect      string
	container    *sqlstore.Container
	client       *whatsmeow.Client
	token        string
	pairingState string
	qrDataURL    string
	pairCode     string
	lastError    string
	pairingBusy  bool
}

type bufferedMessage struct {
	Seq             int64  `json:"seq"`
	ExternalID      string `json:"externalId"`
	ChatJID         string `json:"chatJid"`
	ChatName        string `json:"chatName"`
	SenderJID       string `json:"senderJid"`
	SenderName      string `json:"senderName"`
	IsFromMe        bool   `json:"isFromMe"`
	IsGroup         bool   `json:"isGroup"`
	QuotedMessageID string `json:"quotedMessageId,omitempty"`
	Text            string `json:"text"`
	SentAt          string `json:"sentAt"`
}

func main() {
	store.DeviceProps.Os = proto.String("Personal Dashboard")

	dialect, dsn, err := resolveDatabase()
	if err != nil {
		log.Fatalf("whatsapp-sidecar db config error: %v", err)
	}
	sqlDB, err := sql.Open(dialect, dsn)
	if err != nil {
		log.Fatalf("whatsapp-sidecar sql open failed: %v", err)
	}
	defer sqlDB.Close()
	sqlDB.SetMaxOpenConns(4)

	ctx := context.Background()
	if err := initBufferSchema(ctx, sqlDB, dialect); err != nil {
		log.Fatalf("whatsapp-sidecar schema init failed: %v", err)
	}

	storeDialect := dialect
	if dialect == "pgx" {
		storeDialect = "postgres"
	}
	dbLog := waLog.Stdout("Database", "WARN", true)
	container := sqlstore.NewWithDB(sqlDB, storeDialect, dbLog)
	if err := container.Upgrade(ctx); err != nil {
		log.Fatalf("whatsapp-sidecar sqlstore upgrade failed: %v", err)
	}

	srv := &sidecarServer{
		db:           sqlDB,
		dialect:      dialect,
		container:    container,
		token:        strings.TrimSpace(os.Getenv("SIDECAR_TOKEN")),
		pairingState: "idle",
	}
	if err := srv.initClient(ctx); err != nil {
		log.Printf("whatsapp-sidecar client init warning: %v", err)
		srv.lastError = err.Error()
	}

	mux := http.NewServeMux()
	mux.HandleFunc("/health", srv.handleHealth)
	mux.HandleFunc("/status", srv.requireAuth(srv.handleStatus))
	mux.HandleFunc("/pair/start", srv.requireAuth(srv.handlePairStart))
	mux.HandleFunc("/pair/phone", srv.requireAuth(srv.handlePairPhone))
	mux.HandleFunc("/disconnect", srv.requireAuth(srv.handleDisconnect))
	mux.HandleFunc("/messages", srv.requireAuth(srv.handleMessages))

	addr := strings.TrimSpace(os.Getenv("WHATSAPP_LISTEN_ADDR"))
	if addr == "" {
		addr = "127.0.0.1:8002"
	}
	httpServer := &http.Server{
		Addr:              addr,
		Handler:           mux,
		ReadHeaderTimeout: 10 * time.Second,
	}

	go func() {
		log.Printf("whatsapp-sidecar listening on %s (dialect=%s)", addr, dialect)
		if err := httpServer.ListenAndServe(); err != nil && !errors.Is(err, http.ErrServerClosed) {
			log.Fatalf("whatsapp-sidecar listen failed: %v", err)
		}
	}()

	stop := make(chan os.Signal, 1)
	signal.Notify(stop, syscall.SIGINT, syscall.SIGTERM)
	<-stop

	srv.mu.RLock()
	cl := srv.client
	srv.mu.RUnlock()
	if cl != nil {
		cl.Disconnect()
	}
	shutdownCtx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	_ = httpServer.Shutdown(shutdownCtx)
}

func resolveDatabase() (string, string, error) {
	if sqlitePath := strings.TrimSpace(os.Getenv("WHATSAPP_SQLITE_PATH")); sqlitePath != "" {
		return "sqlite", fmt.Sprintf("file:%s?_pragma=foreign_keys(1)&_pragma=busy_timeout(5000)", sqlitePath), nil
	}
	raw := strings.TrimSpace(os.Getenv("WHATSAPP_DATABASE_URL"))
	if raw == "" {
		raw = strings.TrimSpace(os.Getenv("ConnectionStrings__Postgres"))
	}
	if raw == "" {
		raw = strings.TrimSpace(os.Getenv("DATABASE_URL"))
	}
	if raw == "" {
		fallback := "/tmp/whatsapp-sidecar.db"
		if os.PathSeparator == '\\' {
			fallback = "whatsapp-sidecar.db"
		}
		return "sqlite", fmt.Sprintf("file:%s?_pragma=foreign_keys(1)&_pragma=busy_timeout(5000)", fallback), nil
	}
	if strings.HasPrefix(raw, "postgres://") || strings.HasPrefix(raw, "postgresql://") {
		return "pgx", raw, nil
	}
	// Convert Npgsql key=value; connection string to a postgres:// URI for pgx.
	kv := map[string]string{}
	for _, part := range strings.Split(raw, ";") {
		part = strings.TrimSpace(part)
		if part == "" {
			continue
		}
		idx := strings.IndexByte(part, '=')
		if idx <= 0 {
			continue
		}
		k := strings.ToLower(strings.TrimSpace(part[:idx]))
		v := strings.TrimSpace(part[idx+1:])
		kv[k] = v
	}
	host := kv["host"]
	if host == "" {
		host = kv["server"]
	}
	if host == "" {
		return "", "", errors.New("unsupported database connection string")
	}
	port := kv["port"]
	if port == "" {
		port = "5432"
	}
	dbName := kv["database"]
	user := kv["username"]
	if user == "" {
		user = kv["user id"]
	}
	pass := kv["password"]
	u := &url.URL{
		Scheme: "postgres",
		User:   url.UserPassword(user, pass),
		Host:   fmt.Sprintf("%s:%s", host, port),
		Path:   "/" + dbName,
	}
	q := url.Values{}
	if ssl := strings.ToLower(kv["ssl mode"] + kv["sslmode"]); strings.Contains(ssl, "require") {
		q.Set("sslmode", "require")
	} else if strings.Contains(ssl, "disable") {
		q.Set("sslmode", "disable")
	}
	if len(q) > 0 {
		u.RawQuery = q.Encode()
	}
	return "pgx", u.String(), nil
}

func initBufferSchema(ctx context.Context, db *sql.DB, dialect string) error {
	var ddl string
	if dialect == "pgx" {
		ddl = `
CREATE TABLE IF NOT EXISTS whatsmeow_dashboard_buffer (
	seq BIGSERIAL PRIMARY KEY,
	external_id TEXT NOT NULL UNIQUE,
	chat_jid TEXT NOT NULL,
	chat_name TEXT NOT NULL,
	sender_jid TEXT NOT NULL,
	sender_name TEXT NOT NULL,
	is_from_me BOOLEAN NOT NULL,
	is_group BOOLEAN NOT NULL,
	quoted_msg_id TEXT NOT NULL DEFAULT '',
	body TEXT NOT NULL,
	sent_at_unix BIGINT NOT NULL
);
CREATE INDEX IF NOT EXISTS idx_whatsmeow_dashboard_buffer_sent ON whatsmeow_dashboard_buffer(sent_at_unix);`
	} else {
		ddl = `
CREATE TABLE IF NOT EXISTS whatsmeow_dashboard_buffer (
	seq INTEGER PRIMARY KEY AUTOINCREMENT,
	external_id TEXT NOT NULL UNIQUE,
	chat_jid TEXT NOT NULL,
	chat_name TEXT NOT NULL,
	sender_jid TEXT NOT NULL,
	sender_name TEXT NOT NULL,
	is_from_me INTEGER NOT NULL,
	is_group INTEGER NOT NULL,
	quoted_msg_id TEXT NOT NULL DEFAULT '',
	body TEXT NOT NULL,
	sent_at_unix INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS idx_whatsmeow_dashboard_buffer_sent ON whatsmeow_dashboard_buffer(sent_at_unix);`
	}
	_, err := db.ExecContext(ctx, ddl)
	return err
}

func (s *sidecarServer) initClient(ctx context.Context) error {
	deviceStore, err := s.container.GetFirstDevice(ctx)
	if err != nil {
		return err
	}
	clientLog := waLog.Stdout("Client", "WARN", true)
	cl := whatsmeow.NewClient(deviceStore, clientLog)
	cl.AddEventHandler(s.onWhatsAppEvent)

	s.mu.Lock()
	if s.client != nil {
		s.client.Disconnect()
	}
	s.client = cl
	if cl.Store.ID != nil {
		s.pairingState = "paired"
		s.qrDataURL = ""
		s.pairCode = ""
	} else {
		s.pairingState = "idle"
	}
	s.mu.Unlock()

	if cl.Store.ID != nil {
		if err := cl.Connect(); err != nil {
			return err
		}
	}
	return nil
}

func (s *sidecarServer) onWhatsAppEvent(rawEvt interface{}) {
	switch evt := rawEvt.(type) {
	case *events.PairSuccess:
		s.mu.Lock()
		s.pairingState = "paired"
		s.qrDataURL = ""
		s.pairCode = ""
		s.lastError = ""
		s.mu.Unlock()
	case *events.LoggedOut:
		s.mu.Lock()
		s.pairingState = "idle"
		s.qrDataURL = ""
		s.pairCode = ""
		s.lastError = "Device was unlinked from WhatsApp on your phone."
		s.mu.Unlock()
	case *events.Message:
		s.recordLiveMessage(evt)
	case *events.HistorySync:
		s.recordHistorySync(evt)
	}
}

func (s *sidecarServer) recordLiveMessage(evt *events.Message) {
	if evt == nil || evt.Message == nil {
		return
	}
	chatJID := evt.Info.Chat.ToNonAD().String()
	if isIgnoredChat(chatJID) {
		return
	}
	text, quotedID := extractText(evt.Message)
	text = strings.TrimSpace(text)
	if text == "" {
		return
	}
	senderJID := evt.Info.Sender.ToNonAD().String()
	senderName := strings.TrimSpace(evt.Info.PushName)
	chatName := s.resolveChatName(evt.Info.Chat, evt.Info.IsGroup, senderName)
	if senderName == "" {
		senderName = s.resolveContactName(evt.Info.Sender)
	}
	if evt.Info.IsFromMe {
		senderName = "You"
	}
	sentUnix := evt.Info.Timestamp.UTC().Unix()
	if sentUnix <= 0 {
		sentUnix = time.Now().UTC().Unix()
	}
	extID := chatJID + ":" + string(evt.Info.ID)
	s.insertBuffered(extID, chatJID, chatName, senderJID, senderName, evt.Info.IsFromMe, evt.Info.IsGroup, quotedID, text, sentUnix)
}

func (s *sidecarServer) recordHistorySync(evt *events.HistorySync) {
	if evt == nil || evt.Data == nil {
		return
	}
	cutoff := time.Now().UTC().Add(-7 * 24 * time.Hour).Unix()
	for _, conv := range evt.Data.GetConversations() {
		chatJID := strings.TrimSpace(conv.GetID())
		if chatJID == "" || isIgnoredChat(chatJID) {
			continue
		}
		isGroup := strings.HasSuffix(chatJID, "@g.us")
		chatName := strings.TrimSpace(conv.GetName())
		if chatName == "" {
			chatName = strings.TrimSpace(conv.GetDisplayName())
		}
		if chatName == "" {
			if parsed, err := types.ParseJID(chatJID); err == nil {
				chatName = s.resolveChatName(parsed, isGroup, "")
			} else {
				chatName = shortJID(chatJID)
			}
		}
		for _, histMsg := range conv.GetMessages() {
			webMsg := histMsg.GetMessage()
			if webMsg == nil || webMsg.GetMessage() == nil {
				continue
			}
			ts := int64(webMsg.GetMessageTimestamp())
			if ts < cutoff {
				continue
			}
			text, quotedID := extractText(webMsg.GetMessage())
			text = strings.TrimSpace(text)
			if text == "" {
				continue
			}
			key := webMsg.GetKey()
			fromMe := key.GetFromMe()
			msgID := strings.TrimSpace(key.GetID())
			if msgID == "" {
				continue
			}
			senderJID := strings.TrimSpace(key.GetParticipant())
			if senderJID == "" {
				senderJID = strings.TrimSpace(webMsg.GetParticipant())
			}
			if senderJID == "" {
				senderJID = chatJID
			}
			senderName := strings.TrimSpace(webMsg.GetPushName())
			if fromMe {
				senderName = "You"
			} else if senderName == "" {
				if parsed, err := types.ParseJID(senderJID); err == nil {
					senderName = s.resolveContactName(parsed)
				} else {
					senderName = shortJID(senderJID)
				}
			}
			s.insertBuffered(chatJID+":"+msgID, chatJID, chatName, senderJID, senderName, fromMe, isGroup, quotedID, text, ts)
		}
	}
}

func isIgnoredChat(chatJID string) bool {
	return chatJID == "status@broadcast" ||
		strings.HasSuffix(chatJID, "@broadcast") ||
		strings.HasSuffix(chatJID, "@newsletter")
}

func extractText(msg *waE2E.Message) (string, string) {
	if msg == nil {
		return "", ""
	}
	if inner := msg.GetEphemeralMessage().GetMessage(); inner != nil {
		msg = inner
	}
	if inner := msg.GetViewOnceMessage().GetMessage(); inner != nil {
		msg = inner
	}
	if c := msg.GetConversation(); c != "" {
		return c, ""
	}
	if ext := msg.GetExtendedTextMessage(); ext != nil && ext.GetText() != "" {
		quoted := ""
		if ci := ext.GetContextInfo(); ci != nil {
			quoted = ci.GetStanzaID()
		}
		return ext.GetText(), quoted
	}
	if img := msg.GetImageMessage(); img != nil && img.GetCaption() != "" {
		quoted := ""
		if ci := img.GetContextInfo(); ci != nil {
			quoted = ci.GetStanzaID()
		}
		return "[Image] " + img.GetCaption(), quoted
	}
	if doc := msg.GetDocumentMessage(); doc != nil && doc.GetCaption() != "" {
		return "[Document] " + doc.GetCaption(), ""
	}
	if vid := msg.GetVideoMessage(); vid != nil && vid.GetCaption() != "" {
		return "[Video] " + vid.GetCaption(), ""
	}
	return "", ""
}

func (s *sidecarServer) resolveContactName(jid types.JID) string {
	s.mu.RLock()
	cl := s.client
	s.mu.RUnlock()
	if cl != nil && cl.Store != nil && cl.Store.Contacts != nil {
		if info, err := cl.Store.Contacts.GetContact(context.Background(), jid.ToNonAD()); err == nil && info.Found {
			for _, candidate := range []string{info.FullName, info.PushName, info.FirstName, info.BusinessName} {
				if trimmed := strings.TrimSpace(candidate); trimmed != "" {
					return trimmed
				}
			}
		}
	}
	return shortJID(jid.ToNonAD().String())
}

func (s *sidecarServer) resolveChatName(chat types.JID, isGroup bool, fallbackPush string) string {
	s.mu.RLock()
	cl := s.client
	s.mu.RUnlock()
	if isGroup && cl != nil {
		ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
		defer cancel()
		if info, err := cl.GetGroupInfo(ctx, chat); err == nil && info != nil && strings.TrimSpace(info.Name) != "" {
			return strings.TrimSpace(info.Name)
		}
	}
	if !isGroup {
		if name := s.resolveContactName(chat); name != "" && !strings.HasPrefix(name, "+") {
			return name
		}
		if fallbackPush != "" {
			return fallbackPush
		}
	}
	return shortJID(chat.ToNonAD().String())
}

func shortJID(jid string) string {
	if idx := strings.IndexByte(jid, '@'); idx > 0 {
		user := jid[:idx]
		if digitsOnly(user) {
			return "+" + user
		}
		return user
	}
	return jid
}

func digitsOnly(v string) bool {
	if len(v) < 6 {
		return false
	}
	for i := 0; i < len(v); i++ {
		if v[i] < '0' || v[i] > '9' {
			return false
		}
	}
	return true
}

func (s *sidecarServer) insertBuffered(extID, chatJID, chatName, senderJID, senderName string, fromMe, isGroup bool, quotedID, body string, sentUnix int64) {
	if len(body) > 3800 {
		body = body[:3800]
	}
	ctx, cancel := context.WithTimeout(context.Background(), 4*time.Second)
	defer cancel()

	var query string
	if s.dialect == "pgx" {
		query = `INSERT INTO whatsmeow_dashboard_buffer
			(external_id, chat_jid, chat_name, sender_jid, sender_name, is_from_me, is_group, quoted_msg_id, body, sent_at_unix)
			VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10)
			ON CONFLICT (external_id) DO NOTHING`
	} else {
		query = `INSERT OR IGNORE INTO whatsmeow_dashboard_buffer
			(external_id, chat_jid, chat_name, sender_jid, sender_name, is_from_me, is_group, quoted_msg_id, body, sent_at_unix)
			VALUES (?,?,?,?,?,?,?,?,?,?)`
	}
	_, _ = s.db.ExecContext(ctx, query, extID, chatJID, chatName, senderJID, senderName, fromMe, isGroup, quotedID, body, sentUnix)

	// Keep rolling 14-day window clean.
	pruneBefore := time.Now().UTC().Add(-14 * 24 * time.Hour).Unix()
	if s.dialect == "pgx" {
		_, _ = s.db.ExecContext(ctx, `DELETE FROM whatsmeow_dashboard_buffer WHERE sent_at_unix < $1`, pruneBefore)
	} else {
		_, _ = s.db.ExecContext(ctx, `DELETE FROM whatsmeow_dashboard_buffer WHERE sent_at_unix < ?`, pruneBefore)
	}
}

func (s *sidecarServer) requireAuth(next http.HandlerFunc) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		if s.token != "" {
			provided := r.Header.Get("X-Sidecar-Token")
			if len(provided) != len(s.token) || subtle.ConstantTimeCompare([]byte(provided), []byte(s.token)) != 1 {
				writeJSON(w, http.StatusUnauthorized, map[string]any{"error": "bad sidecar token"})
				return
			}
		}
		next(w, r)
	}
}

func (s *sidecarServer) handleHealth(w http.ResponseWriter, _ *http.Request) {
	writeJSON(w, http.StatusOK, map[string]any{"status": "ok", "service": "whatsapp-sidecar"})
}

func (s *sidecarServer) handleStatus(w http.ResponseWriter, r *http.Request) {
	writeJSON(w, http.StatusOK, s.buildStatus(r.Context()))
}

func (s *sidecarServer) buildStatus(ctx context.Context) map[string]any {
	s.mu.RLock()
	cl := s.client
	pairingState := s.pairingState
	qrDataURL := s.qrDataURL
	pairCode := s.pairCode
	lastErr := s.lastError
	s.mu.RUnlock()

	loggedIn := cl != nil && cl.Store != nil && cl.Store.ID != nil
	connected := cl != nil && cl.IsConnected()
	jid := ""
	pushName := ""
	if loggedIn {
		jid = shortJID(cl.Store.ID.ToNonAD().String())
		pushName = strings.TrimSpace(cl.Store.PushName)
		pairingState = "paired"
		qrDataURL = ""
	}

	var count int64
	var maxSent sql.NullInt64
	_ = s.db.QueryRowContext(ctx, `SELECT COUNT(*), MAX(sent_at_unix) FROM whatsmeow_dashboard_buffer`).Scan(&count, &maxSent)
	var lastMsg any
	if maxSent.Valid && maxSent.Int64 > 0 {
		lastMsg = time.Unix(maxSent.Int64, 0).UTC().Format(time.RFC3339)
	}

	return map[string]any{
		"configured":    true,
		"connected":     connected,
		"loggedIn":      loggedIn,
		"account":       jid,
		"pushName":      pushName,
		"pairingState":  pairingState,
		"qrDataUrl":     qrDataURL,
		"pairCode":      pairCode,
		"bufferedCount": count,
		"lastMessageAt": lastMsg,
		"lastError":     lastErr,
	}
}

func (s *sidecarServer) handlePairStart(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		writeJSON(w, http.StatusMethodNotAllowed, map[string]any{"error": "POST required"})
		return
	}
	s.mu.Lock()
	if s.client != nil && s.client.Store != nil && s.client.Store.ID != nil {
		cl := s.client
		s.mu.Unlock()
		if !cl.IsConnected() {
			_ = cl.Connect()
		}
		writeJSON(w, http.StatusOK, s.buildStatus(r.Context()))
		return
	}
	if s.pairingBusy && s.qrDataURL != "" {
		s.mu.Unlock()
		writeJSON(w, http.StatusOK, s.buildStatus(r.Context()))
		return
	}
	if s.client != nil {
		s.client.Disconnect()
	}
	s.pairingBusy = true
	s.pairingState = "waiting_qr"
	s.qrDataURL = ""
	s.pairCode = ""
	s.lastError = ""
	s.mu.Unlock()

	if err := s.initClient(r.Context()); err != nil {
		s.mu.Lock()
		s.pairingBusy = false
		s.pairingState = "error"
		s.lastError = err.Error()
		s.mu.Unlock()
		writeJSON(w, http.StatusBadGateway, map[string]any{"error": err.Error()})
		return
	}

	s.mu.RLock()
	cl := s.client
	s.mu.RUnlock()

	qrChan, err := cl.GetQRChannel(context.Background())
	if err != nil {
		s.mu.Lock()
		s.pairingBusy = false
		s.pairingState = "error"
		s.lastError = err.Error()
		s.mu.Unlock()
		writeJSON(w, http.StatusBadGateway, map[string]any{"error": err.Error()})
		return
	}

	firstQR := make(chan struct{}, 1)
	go func() {
		defer func() {
			s.mu.Lock()
			s.pairingBusy = false
			s.mu.Unlock()
		}()
		for item := range qrChan {
			switch item.Event {
			case "code":
				dataURL := encodeQRDataURL(item.Code)
				s.mu.Lock()
				s.pairingState = "waiting_qr"
				s.qrDataURL = dataURL
				s.lastError = ""
				s.mu.Unlock()
				select {
				case firstQR <- struct{}{}:
				default:
				}
			case "success":
				s.mu.Lock()
				s.pairingState = "paired"
				s.qrDataURL = ""
				s.pairCode = ""
				s.lastError = ""
				s.mu.Unlock()
				select {
				case firstQR <- struct{}{}:
				default:
				}
			default:
				s.mu.Lock()
				if cl.Store.ID == nil {
					s.pairingState = "idle"
					s.qrDataURL = ""
					if item.Event == "timeout" {
						s.lastError = "QR code expired. Choose Generate QR to try again."
					}
				}
				s.mu.Unlock()
				select {
				case firstQR <- struct{}{}:
				default:
				}
			}
		}
	}()

	if err := cl.Connect(); err != nil {
		s.mu.Lock()
		s.pairingBusy = false
		s.pairingState = "error"
		s.lastError = err.Error()
		s.mu.Unlock()
		writeJSON(w, http.StatusBadGateway, map[string]any{"error": err.Error()})
		return
	}

	select {
	case <-firstQR:
	case <-time.After(7 * time.Second):
	case <-r.Context().Done():
	}
	writeJSON(w, http.StatusOK, s.buildStatus(r.Context()))
}

var digitsRegex = regexp.MustCompile(`[^0-9]+`)

func (s *sidecarServer) handlePairPhone(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		writeJSON(w, http.StatusMethodNotAllowed, map[string]any{"error": "POST required"})
		return
	}
	var body struct {
		Phone string `json:"phone"`
	}
	if err := json.NewDecoder(r.Body).Decode(&body); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]any{"error": "invalid JSON body"})
		return
	}
	cleanPhone := digitsRegex.ReplaceAllString(body.Phone, "")
	if len(cleanPhone) < 8 || len(cleanPhone) > 16 {
		writeJSON(w, http.StatusBadRequest, map[string]any{"error": "Enter your full phone number with country code (e.g. +353 87 ...)."})
		return
	}

	s.mu.RLock()
	cl := s.client
	s.mu.RUnlock()
	if cl == nil {
		if err := s.initClient(r.Context()); err != nil {
			writeJSON(w, http.StatusBadGateway, map[string]any{"error": err.Error()})
			return
		}
		s.mu.RLock()
		cl = s.client
		s.mu.RUnlock()
	}
	if cl.Store.ID != nil {
		writeJSON(w, http.StatusOK, s.buildStatus(r.Context()))
		return
	}
	if !cl.IsConnected() {
		if err := cl.Connect(); err != nil {
			writeJSON(w, http.StatusBadGateway, map[string]any{"error": err.Error()})
			return
		}
	}
	code, err := cl.PairPhone(r.Context(), cleanPhone, true, whatsmeow.PairClientChrome, "Chrome (Windows)")
	if err != nil {
		writeJSON(w, http.StatusBadGateway, map[string]any{"error": err.Error()})
		return
	}
	s.mu.Lock()
	s.pairCode = code
	s.pairingState = "waiting_qr"
	s.lastError = ""
	s.mu.Unlock()
	writeJSON(w, http.StatusOK, s.buildStatus(r.Context()))
}

func (s *sidecarServer) handleDisconnect(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost && r.Method != http.MethodDelete {
		writeJSON(w, http.StatusMethodNotAllowed, map[string]any{"error": "POST or DELETE required"})
		return
	}
	s.mu.RLock()
	cl := s.client
	s.mu.RUnlock()

	if cl != nil {
		ctx, cancel := context.WithTimeout(r.Context(), 8*time.Second)
		if cl.Store != nil && cl.Store.ID != nil {
			_ = cl.Logout(ctx)
		}
		cancel()
		cl.Disconnect()
	}
	_, _ = s.db.ExecContext(r.Context(), `DELETE FROM whatsmeow_dashboard_buffer`)
	s.mu.Lock()
	s.pairingState = "idle"
	s.qrDataURL = ""
	s.pairCode = ""
	s.lastError = ""
	s.pairingBusy = false
	s.mu.Unlock()
	_ = s.initClient(r.Context())
	writeJSON(w, http.StatusOK, s.buildStatus(r.Context()))
}

func (s *sidecarServer) handleMessages(w http.ResponseWriter, r *http.Request) {
	afterSeq, _ := strconv.ParseInt(r.URL.Query().Get("after_seq"), 10, 64)
	limit, _ := strconv.Atoi(r.URL.Query().Get("limit"))
	if limit <= 0 || limit > 500 {
		limit = 250
	}

	var query string
	if s.dialect == "pgx" {
		query = `SELECT seq, external_id, chat_jid, chat_name, sender_jid, sender_name, is_from_me, is_group, quoted_msg_id, body, sent_at_unix
			FROM whatsmeow_dashboard_buffer WHERE seq > $1 ORDER BY seq ASC LIMIT $2`
	} else {
		query = `SELECT seq, external_id, chat_jid, chat_name, sender_jid, sender_name, is_from_me, is_group, quoted_msg_id, body, sent_at_unix
			FROM whatsmeow_dashboard_buffer WHERE seq > ? ORDER BY seq ASC LIMIT ?`
	}
	rows, err := s.db.QueryContext(r.Context(), query, afterSeq, limit+1)
	if err != nil {
		writeJSON(w, http.StatusInternalServerError, map[string]any{"error": err.Error()})
		return
	}
	defer rows.Close()

	items := make([]bufferedMessage, 0, limit)
	nextSeq := afterSeq
	hasMore := false
	for rows.Next() {
		var m bufferedMessage
		var sentUnix int64
		if err := rows.Scan(&m.Seq, &m.ExternalID, &m.ChatJID, &m.ChatName, &m.SenderJID, &m.SenderName,
			&m.IsFromMe, &m.IsGroup, &m.QuotedMessageID, &m.Text, &sentUnix); err != nil {
			continue
		}
		if len(items) == limit {
			hasMore = true
			break
		}
		m.SentAt = time.Unix(sentUnix, 0).UTC().Format(time.RFC3339)
		items = append(items, m)
		if m.Seq > nextSeq {
			nextSeq = m.Seq
		}
	}
	writeJSON(w, http.StatusOK, map[string]any{
		"messages": items,
		"nextSeq":  nextSeq,
		"hasMore":  hasMore,
	})
}

func encodeQRDataURL(code string) string {
	png, err := qrcode.Encode(code, qrcode.Medium, 280)
	if err != nil {
		return ""
	}
	return "data:image/png;base64," + base64.StdEncoding.EncodeToString(png)
}

func writeJSON(w http.ResponseWriter, status int, payload any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.Header().Set("Cache-Control", "no-store")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(payload)
}
