package core

import (
	"reflect"
	"strconv"
	"strings"
	"testing"
	"time"
)

func TestBucketBounds(t *testing.T) {
	s := NewStats("", nil)
	s.SetBucket(1)
	ev := Event{HasTime: true}
	for i := range maxBuckets {
		ev.Instant = time.Unix(int64(i), 0)
		if err := s.Add(ev); err != nil {
			t.Fatal(err)
		}
	}
	if err := s.Add(ev); err != nil {
		t.Fatal(err)
	}
	ev.Instant = time.Unix(maxBuckets, 0)
	if err := s.Add(ev); err == nil || err.Code != CodeInvalidInput {
		t.Fatal(err)
	}
	s = NewStats("key", nil)
	s.SetBucket(1)
	for i := range maxGroups {
		ev.Instant = time.Unix(int64(i/2), 0)
		ev.group = &groupKey{"string", strconv.Itoa(i % 2)}
		if err := s.Add(ev); err != nil {
			t.Fatal(err)
		}
	}
	ev.Instant = time.Unix(maxGroups, 0)
	if err := s.Add(ev); err == nil || err.Code != CodeInvalidInput {
		t.Fatal(err)
	}
	s = NewStats("key", nil)
	s.SetBucket(1)
	ev.group = &groupKey{"string", strings.Repeat("x", maxGroupBytes/2)}
	for i := range 2 {
		ev.Instant = time.Unix(int64(i), 0)
		for range 2 {
			if err := s.Add(ev); err != nil {
				t.Fatal(err)
			}
		}
	}
	ev.Instant = time.Unix(2, 0)
	if err := s.Add(ev); err == nil || err.Code != CodeInvalidInput || strings.Contains(err.Message, "xxx") {
		t.Fatal(err)
	}
}

func TestRankingMatchesFullSort(t *testing.T) {
	counts := map[groupKey]int{{kind: "missing"}: 10, {kind: "boolean", value: "true"}: 10}
	for i := range 4096 {
		for _, kind := range []string{"number", "string"} {
			counts[groupKey{kind, strconv.Itoa(i)}] = 1 + i%11
		}
	}
	all := rankGroups(counts, nil, nil)
	for _, n := range []int{1, 5, 31, 512, 2048, 2049, 65536} {
		got := rankGroups(counts, &n, nil)
		keep := min(n, len(counts))
		omitted := 0
		for _, row := range all.Groups[keep:] {
			omitted += row.Count
		}
		if !reflect.DeepEqual(got.Groups, all.Groups[:keep]) || got.Distinct != len(counts) || got.Omitted != omitted {
			t.Fatalf("N=%d 与全排序不一致", n)
		}
	}
}

func TestBucketReference(t *testing.T) {
	s := NewStats("", nil)
	s.SetBucket(300)
	instant := time.Unix(-1, 0).UTC()
	if err := s.Add(Event{HasTime: true, Instant: instant}); err != nil {
		t.Fatal(err)
	}
	s.Finish()
	if s.ByTime.Buckets[0].Start != instant.Truncate(5*time.Minute).Format(time.RFC3339) {
		t.Fatal(s.ByTime)
	}
}
