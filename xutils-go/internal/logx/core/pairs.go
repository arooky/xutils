package core

// 两列按位置和类型独立比较，键名和值中都可包含分隔符。
type pairKey [2]groupKey

func (p pairKey) compare(other pairKey) int {
	if order := p[0].compare(other[0]); order != 0 {
		return order
	}
	return p[1].compare(other[1])
}

type PairStats struct {
	Fields   [2]string   `json:"fields"`
	Top      *int        `json:"top"`
	Distinct int         `json:"distinct"`
	Omitted  int         `json:"omitted"`
	Groups   []PairGroup `json:"groups"`
	counts   map[pairKey]int
}

type PairGroup struct {
	Values [2]GroupValue `json:"values"`
	Count  int           `json:"count"`
}

type GroupValue struct {
	Type  string  `json:"type"`
	Value *string `json:"value"`
}

func (in Input) NewStats(top *int) *Stats {
	if in.GroupWith == "" {
		s := NewStats(in.GroupBy, top)
		if in.ratio != nil && s.ByField != nil {
			s.ByField.RatioKey = in.ratio.key
			// 只说明分母是否受同键条件限制，不重复输出条件值。
			filtered := false
			if in.fields != nil {
				for _, test := range in.fields.tests {
					if test.key == in.ratio.key {
						filtered = true
						break
					}
				}
			}
			s.ByField.RatioKeyFiltered = &filtered
			s.ratioCounts = make(map[groupKey]int)
		}
		return s
	}
	s := NewStats("", nil)
	s.ByPair = &PairStats{
		Fields: [2]string{in.GroupBy, in.GroupWith},
		Top:    top,
		counts: make(map[pairKey]int),
	}
	return s
}

func (p *PairStats) finish() {
	rows, omitted := rank(p.counts, p.Top)
	p.Distinct, p.Omitted = len(p.counts), omitted
	p.Groups = make([]PairGroup, len(rows))
	for i, row := range rows {
		p.Groups[i].Count = row.count
		for j, key := range row.key {
			p.Groups[i].Values[j] = GroupValue{Type: key.kind, Value: key.outputValue()}
		}
	}
	p.counts = nil
}
