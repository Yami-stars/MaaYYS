package main

import (
	"testing"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
)

func TestParseSwitchSoulParams(t *testing.T) {
	if _, err := parseSwitchSoulParams(""); err == nil {
		t.Fatal("empty params should fail")
	}
	p, err := parseSwitchSoulParams(`{"group_name":"g1","team_name":"t1"}`)
	if err != nil {
		t.Fatal(err)
	}
	if p.GroupName != "g1" || p.TeamName != "t1" {
		t.Fatalf("bad fields: %+v", p)
	}
	if p.ApplyDX != 386 || p.ApplyDY != 6 || p.StepWaitMS != 800 || p.ConfirmText != "确定" {
		t.Fatalf("bad defaults: %+v", p)
	}
	p2, err := parseSwitchSoulParams(`{"group_name":"g","team_name":"t","apply_dx":10,"verify":false,"dry_run":true}`)
	if err != nil {
		t.Fatal(err)
	}
	if p2.ApplyDX != 10 || *p2.Verify || !p2.DryRun {
		t.Fatalf("bad override: %+v", p2)
	}
}

func TestPickOCRLineAndApplyOffset(t *testing.T) {
	lines := []ocrItem{
		{Text: "t10", Box: maa.Rect{0, 0, 10, 10}},
		{Text: "t1", Box: maa.Rect{564, 150, 80, 30}},
	}
	it, ok := pickOCRLine(lines, "t1")
	if !ok || it.Text != "t1" {
		t.Fatalf("exact pick failed: %+v", it)
	}
	if _, ok := pickOCRLine(lines, "none"); ok {
		t.Fatal("should not match")
	}
	x, y := applyButtonCenter(it, 386, 6, 1.0, 1.0)
	if x != 990 || y != 171 {
		t.Fatalf("offset wrong: %d,%d", x, y)
	}
	x, y = applyButtonCenter(it, 386, 6, 0.5, 0.5)
	if x != 797 || y != 168 {
		t.Fatalf("scaled offset wrong: %d,%d", x, y)
	}
}
