package core

import (
	"context"
	"fmt"
	"sort"
	"strings"

	"github.com/miekg/dns"
)

// FormatSOAValue 把权威字段拼成规范 RDATA 一行（不去尾点）。
func FormatSOAValue(d SOAData) string {
	return fmt.Sprintf("%s %s %d %d %d %d %d", d.MName, d.RName, d.Serial, d.Refresh, d.Retry, d.Expire, d.Minimum)
}

func soaUint(v uint32) *uint32 {
	x := v
	return &x
}

func soaRecord(d SOAData, ttl *uint32) Record {
	return Record{
		Type:    "SOA",
		Value:   FormatSOAValue(d),
		TTL:     ttl,
		MName:   d.MName,
		RName:   d.RName,
		Serial:  soaUint(d.Serial),
		Refresh: soaUint(d.Refresh),
		Retry:   soaUint(d.Retry),
		Expire:  soaUint(d.Expire),
		Minimum: soaUint(d.Minimum),
	}
}

func classifySOA(items []SOAData) []Record {
	var recs []Record
	seen := map[string]struct{}{}
	for _, d := range items {
		d.MName = strings.TrimSpace(d.MName)
		d.RName = strings.TrimSpace(d.RName)
		if d.MName == "" || d.RName == "" {
			continue
		}
		val := FormatSOAValue(d)
		if _, ok := seen[val]; ok {
			continue
		}
		seen[val] = struct{}{}
		recs = append(recs, soaRecord(d, nil))
	}
	sort.Slice(recs, func(i, j int) bool {
		return recs[i].Value < recs[j].Value
	})
	return recs
}

func soaDataFromRR(rr *dns.SOA) (SOAData, bool) {
	if rr == nil {
		return SOAData{}, false
	}
	d := SOAData{
		MName:   strings.TrimSpace(rr.Ns),
		RName:   strings.TrimSpace(rr.Mbox),
		Serial:  rr.Serial,
		Refresh: rr.Refresh,
		Retry:   rr.Retry,
		Expire:  rr.Expire,
		Minimum: rr.Minttl,
	}
	if d.MName == "" || d.RName == "" {
		return SOAData{}, false
	}
	return d, true
}

func soaRecordsFromRR(rrs []dns.RR, withTTL bool) []Record {
	type item struct {
		d   SOAData
		ttl *uint32
		val string
	}
	var items []item
	seen := map[string]struct{}{}
	for _, rr := range rrs {
		soa, ok := rr.(*dns.SOA)
		if !ok {
			continue
		}
		d, ok := soaDataFromRR(soa)
		if !ok {
			continue
		}
		val := FormatSOAValue(d)
		if _, ok := seen[val]; ok {
			continue
		}
		seen[val] = struct{}{}
		items = append(items, item{d: d, ttl: optionalTTL(soa.Hdr.Ttl, withTTL), val: val})
	}
	sort.Slice(items, func(i, j int) bool {
		return items[i].val < items[j].val
	})
	recs := make([]Record, 0, len(items))
	for _, it := range items {
		recs = append(recs, soaRecord(it.d, it.ttl))
	}
	return recs
}

func defaultLookupSOA(ctx context.Context, name string) ([]SOAData, error) {
	servers := systemNameservers()
	if len(servers) == 0 {
		return nil, fmt.Errorf("dns: no system nameserver")
	}
	var last error
	for _, srv := range servers {
		rrs, err := defaultExchange(ctx, srv, name, dns.TypeSOA)
		if err != nil {
			last = err
			if isNotFound(err) {
				return nil, err
			}
			continue
		}
		var out []SOAData
		seen := map[string]struct{}{}
		for _, rr := range rrs {
			soa, ok := rr.(*dns.SOA)
			if !ok {
				continue
			}
			d, ok := soaDataFromRR(soa)
			if !ok {
				continue
			}
			val := FormatSOAValue(d)
			if _, dup := seen[val]; dup {
				continue
			}
			seen[val] = struct{}{}
			out = append(out, d)
		}
		return out, nil
	}
	if last != nil {
		return nil, last
	}
	return nil, fmt.Errorf("dns: no system nameserver")
}
