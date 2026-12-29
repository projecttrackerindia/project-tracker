// The front of the virus scanner: starts clamd, then streams request bodies to it. Only Go's standard library.
// It never writes a file's name, content or finding to the log; it isn't even told the name.
//
//	POST /scan   body = the file   ->  {"result":"clean|found|partial|error","name":"...","engine":"1.5.5/28210","signatures":"2026-12-13T06:26:32Z"}
//	GET  /ready                    ->  the same shape, result "ready"
package main

import (
	"context"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"os"
	"os/exec"
	"os/signal"
	"strings"
	"syscall"
	"time"
)

const (
	socket   = "/tmp/clamd.sock"
	maxBytes = 100 << 20 // as StreamMaxLength in clamd.conf
	scanTime = 110 * time.Second
)

type answer struct {
	Result     string `json:"result"`
	Name       string `json:"name,omitempty"`
	Engine     string `json:"engine,omitempty"`
	Signatures string `json:"signatures,omitempty"`
}

var version answer // read once: signatures only change with a new image

// ask sends one command to clamd, then the body (if any) in pieces, and returns clamd's one-line reply.
func ask(command string, body io.Reader, limit time.Duration) (string, error) {
	c, err := net.DialTimeout("unix", socket, 5*time.Second)
	if err != nil {
		return "", err
	}
	defer c.Close()
	_ = c.SetDeadline(time.Now().Add(limit))
	if _, err = io.WriteString(c, "z"+command+"\x00"); err != nil {
		return "", err
	}
	if body != nil {
		buf := make([]byte, 4+128<<10)
		for {
			n, readErr := body.Read(buf[4:])
			if n > 0 {
				binary.BigEndian.PutUint32(buf, uint32(n))
				if _, err = c.Write(buf[:4+n]); err != nil {
					break // clamd stopped listening: its reply says why
				}
			}
			if readErr == io.EOF {
				_, _ = c.Write([]byte{0, 0, 0, 0})
				break
			}
			if readErr != nil {
				return "", readErr // the sender went away: half a file is never called clean
			}
		}
	}
	reply, err := io.ReadAll(io.LimitReader(c, 4096))
	if len(reply) == 0 && err != nil {
		return "", err
	}
	return strings.Trim(string(reply), "\x00\r\n "), nil
}

func scan(body io.Reader) answer {
	a := version
	reply, err := ask("INSTREAM", body, scanTime)
	reply = strings.TrimPrefix(reply, "stream: ")
	switch {
	case err != nil:
		a.Result = "error"
	case reply == "OK":
		a.Result = "clean"
	case strings.HasSuffix(reply, " FOUND"):
		a.Result, a.Name = "found", strings.TrimSuffix(reply, " FOUND")
		if strings.HasPrefix(a.Name, "Heuristics.Limits.Exceeded") {
			a.Result = "partial" // too big or too deep to look at all of it
		}
	default:
		a.Result = "error"
	}
	return a
}

func send(w http.ResponseWriter, status int, a answer) {
	w.Header().Set("Content-Type", "application/json")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(a)
}

func handler() http.Handler {
	m := http.NewServeMux()
	m.HandleFunc("GET /ready", func(w http.ResponseWriter, _ *http.Request) {
		a := version
		a.Result = "ready"
		if r, err := ask("PING", nil, 5*time.Second); err != nil || r != "PONG" {
			a.Result = "error"
			send(w, http.StatusServiceUnavailable, a)
			return
		}
		send(w, http.StatusOK, a)
	})
	m.HandleFunc("POST /scan", func(w http.ResponseWriter, r *http.Request) {
		if r.ContentLength > maxBytes {
			send(w, http.StatusRequestEntityTooLarge, answer{Result: "error"})
			return
		}
		a := scan(http.MaxBytesReader(w, r.Body, maxBytes))
		if a.Result == "error" {
			send(w, http.StatusServiceUnavailable, a)
			return
		}
		send(w, http.StatusOK, a)
	})
	return m
}

// start runs clamd and waits until it has read its signatures. What clamd prints is kept only until then.
func start(ctx context.Context) (*exec.Cmd, error) {
	_ = os.Remove(socket)
	cmd := exec.CommandContext(ctx, "clamd", "--foreground", "--config-file=/etc/clamav/clamd.conf")
	cmd.Env = append(os.Environ(), "MALLOC_ARENA_MAX=2")
	if err := cmd.Start(); err != nil {
		return nil, err
	}
	began := time.Now()
	gone := make(chan error, 1)
	go func() { gone <- cmd.Wait(); close(gone) }()
	for time.Since(began) < 4*time.Minute {
		select {
		case err := <-gone:
			return nil, fmt.Errorf("clamd stopped while starting: %v (not enough memory?)", err)
		case <-time.After(200 * time.Millisecond):
		}
		if r, err := ask("PING", nil, 5*time.Second); err == nil && r == "PONG" {
			v, err := ask("VERSION", nil, 5*time.Second)
			if err != nil {
				return nil, err
			}
			readVersion(v)
			log.Printf("ready in %.1f s, signatures %s", time.Since(began).Seconds(), version.Signatures)
			go func() { // without its engine this instance is useless: stop, and Cloud Run starts another
				if err, open := <-gone; open && ctx.Err() == nil {
					log.Fatalf("clamd stopped: %v", err)
				}
			}()
			return cmd, nil
		}
	}
	return nil, errors.New("clamd did not start in 4 minutes")
}

// readVersion splits "ClamAV 1.5.5/28210/Sun Dec 13 06:26:32 2026".
func readVersion(v string) {
	p := strings.SplitN(strings.TrimPrefix(v, "ClamAV "), "/", 3)
	version.Engine = p[0]
	if len(p) == 3 {
		version.Engine += "/" + p[1]
		if t, err := time.Parse(time.ANSIC, p[2]); err == nil {
			version.Signatures = t.UTC().Format(time.RFC3339)
		}
	}
}

// The standard harmless test text, put together here so that no scanner stops at this file.
func eicar() string {
	return `X5O!P%@AP[4\PZX54(P^)7CC)7}$` + "EICAR-STANDARD-" + "ANTIVIRUS-TEST-FILE" + "!$H+H*"
}

func main() {
	log.SetFlags(0)
	ctx, stop := signal.NotifyContext(context.Background(), syscall.SIGTERM, os.Interrupt)
	defer stop()
	if _, err := start(ctx); err != nil {
		log.Fatal(err)
	}
	if len(os.Args) > 1 && os.Args[1] == "selftest" { // the weekly build runs this before it goes live
		if a := scan(strings.NewReader(eicar())); a.Result != "found" {
			log.Fatalf("the test file was not found: %s", a.Result)
		}
		if a := scan(strings.NewReader("Minutes of the Monday meeting\n")); a.Result != "clean" {
			log.Fatalf("a plain text file was not clean: %s", a.Result)
		}
		log.Print("self-test passed")
		return
	}

	port := os.Getenv("PORT")
	if port == "" {
		port = "8080"
	}
	// HTTP/2 without TLS is what Cloud Run speaks to a container with --use-http2, and what lifts its 32 MiB request limit.
	var p http.Protocols
	p.SetHTTP1(true)
	p.SetUnencryptedHTTP2(true)
	s := &http.Server{Addr: ":" + port, Handler: handler(), Protocols: &p, ReadHeaderTimeout: 10 * time.Second,
		HTTP2: &http.HTTP2Config{MaxReceiveBufferPerStream: 1 << 20, MaxReceiveBufferPerConnection: 2 << 20}}
	go func() {
		<-ctx.Done()
		c, cancel := context.WithTimeout(context.Background(), 8*time.Second)
		defer cancel()
		_ = s.Shutdown(c)
	}()
	if err := s.ListenAndServe(); !errors.Is(err, http.ErrServerClosed) {
		log.Fatal(err)
	}
}
