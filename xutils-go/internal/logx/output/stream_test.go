package output

import (
	"bytes"
	"errors"
	"io"
	"testing"

	"github.com/xutils/xutils-go/internal/logx/core"
)

func TestStreamedJSONIsByteIdenticalToExistingRenderer(t *testing.T) {
	for _, events := range [][]core.Event{
		{},
		{{Path: "中文<>&", Line: 1, Message: "\n\t\"", Raw: "raw"}},
		{{Message: ""}, {Path: "b", Role: "context", Message: "second"}},
	} {
		report := &core.LogReport{Path: "x", Paths: []string{"x"}, Scanned: 5, Matched: len(events), Events: events}
		var full, stream bytes.Buffer
		if err := WriteJSON(&full, report, true, nil); err != nil {
			t.Fatal(err)
		}
		if err := WriteJSONEvents(&stream, report, func(emit func(core.Event) error) error {
			for _, ev := range events {
				if err := emit(ev); err != nil {
					return err
				}
			}
			return nil
		}); err != nil {
			t.Fatal(err)
		}
		if !bytes.Equal(full.Bytes(), stream.Bytes()) {
			t.Fatalf("JSON布局变化\nfull=%s\nstream=%s", full.String(), stream.String())
		}
	}
}

type failedWriter struct{}

func (failedWriter) Write([]byte) (int, error) { return 0, io.ErrClosedPipe }
func TestStreamedJSONPropagatesWriterAndReplayFailure(t *testing.T) {
	report := &core.LogReport{Events: []core.Event{}}
	if err := WriteJSONEvents(failedWriter{}, report, func(func(core.Event) error) error { return nil }); !errors.Is(err, io.ErrClosedPipe) {
		t.Fatal(err)
	}
	if err := WriteJSONEvents(io.Discard, report, func(func(core.Event) error) error { return io.ErrUnexpectedEOF }); !errors.Is(err, io.ErrUnexpectedEOF) {
		t.Fatal(err)
	}
}
