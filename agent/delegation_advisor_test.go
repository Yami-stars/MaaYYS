package main

import (
	"os"
	"testing"
)

// 推荐式神那一行常被 OCR 读成一整条（实测「招福达摩奉为达摩大吉达摩」），
// 这里用真实的半身像库名录验证：分词能把连写的多个名字还原出来。
func TestSegmentConcatenatedAdvisorNames(t *testing.T) {
	idx := "../data/wiki_busts/index.json"
	if _, err := os.Stat(idx); err != nil {
		t.Skip("没有半身像库")
	}
	set := knownBustNames(idx)
	if len(set) < 50 {
		t.Fatalf("名录只有 %d 个名字，索引没加载成功", len(set))
	}
	cases := []struct {
		text string
		want []string
	}{
		{"招福达摩奉为达摩大吉达摩", []string{"招福达摩", "奉为达摩", "大吉达摩"}},
		{"鲤鱼精金鱼姬海坊主河童", []string{"鲤鱼精", "金鱼姬", "海坊主", "河童"}},
	}
	for _, c := range cases {
		segs, ok := segmentNames(c.text, set, 6)
		if !ok {
			t.Fatalf("%s 分词失败", c.text)
		}
		if len(segs) != len(c.want) {
			t.Fatalf("%s → %v，want %v", c.text, segs, c.want)
		}
		for i := range segs {
			if segs[i] != c.want[i] {
				t.Fatalf("%s → %v，want %v", c.text, segs, c.want)
			}
		}
	}
}
