package main

import (
	"encoding/binary"
	"errors"
	"io"
	"net"
	"net/http/httptest"
	"os"
	"strings"
	"testing"
	"testing/iotest"
)

// A stand-in for clamd on the real socket path: reads the pieces and gives a fixed reply.
func fakeClamd(t *testing.T, reply string) *int {
	t.Helper()
	_ = os.Remove(socket)
	l, err := net.Listen("unix", socket)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { l.Close() })
	got := new(int)
	go func() {
		for {
			c, err := l.Accept()
			if err != nil {
				return
			}
			cmd := make([]byte, len("zINSTREAM\x00"))
			_, _ = io.ReadFull(c, cmd)
			for {
				var n uint32
				if binary.Read(c, binary.BigEndian, &n) != nil || n == 0 {
					break
				}
				m, _ := io.CopyN(io.Discard, c, int64(n))
				*got += int(m)
			}
			_, _ = io.WriteString(c, reply+"\x00")
			c.Close()
		}
	}()
	return got
}

func TestReplies(t *testing.T) {
	for reply, want := range map[string]string{
		"stream: OK": "clean",
		"stream: Eicar-Test-Signature FOUND":                   "found",
		"stream: Heuristics.Limits.Exceeded.MaxFileSize FOUND": "partial",
		"INSTREAM size limit exceeded. ERROR":                  "error",
		"": "error",
	} {
		fakeClamd(t, reply)
		if a := scan(strings.NewReader("hello")); a.Result != want {
			t.Errorf("%q gave %s, want %s", reply, a.Result, want)
		}
	}
}

func TestWholeBodyArrives(t *testing.T) {
	got := fakeClamd(t, "stream: OK")
	w := httptest.NewRecorder()
	handler().ServeHTTP(w, httptest.NewRequest("POST", "/scan", strings.NewReader(strings.Repeat("a", 3<<20))))
	if w.Code != 200 || *got != 3<<20 {
		t.Fatalf("status %d, %d bytes", w.Code, *got)
	}
}

func TestHalfAFileIsNeverClean(t *testing.T) {
	fakeClamd(t, "stream: OK")
	if a := scan(io.MultiReader(strings.NewReader("half"), iotest.ErrReader(errors.New("gone")))); a.Result != "error" {
		t.Fatal(a.Result)
	}
}

func TestVersion(t *testing.T) {
	readVersion("ClamAV 1.5.5/28210/Sun Dec 13 06:26:32 2026")
	if version.Engine != "1.5.5/28210" || version.Signatures != "2026-12-13T06:26:32Z" {
		t.Fatalf("%+v", version)
	}
}
