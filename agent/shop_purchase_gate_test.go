package main

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func TestShopGatePeriodToken(t *testing.T) {
	monday := time.Date(2026, 12, 21, 9, 0, 0, 0, time.Local)
	sunday := time.Date(2026, 12, 20, 23, 59, 0, 0, time.Local)

	for _, p := range []string{"", "weekly", "WEEKLY", "每周", "每周一次"} {
		kind, token, err := shopGatePeriodToken(p, monday)
		if err != nil || kind != shopGatePeriodWeekly || token != "2026-W52" {
			t.Fatalf("period=%q -> kind=%q token=%q err=%v", p, kind, token, err)
		}
	}
	// 周日仍属上一 ISO 周（周一为界）
	_, sundayToken, err := shopGatePeriodToken("weekly", sunday)
	if err != nil || sundayToken != "2026-W51" {
		t.Fatalf("周日 token 不对: %q err=%v", sundayToken, err)
	}
	for _, p := range []string{"daily", "DAILY", "每日", "每日一次", "每天"} {
		kind, token, err := shopGatePeriodToken(p, monday)
		if err != nil || kind != shopGatePeriodDaily || token != "2026-12-21" {
			t.Fatalf("period=%q -> kind=%q token=%q err=%v", p, kind, token, err)
		}
	}
	if _, _, err := shopGatePeriodToken("monthly", monday); err == nil {
		t.Fatalf("非法周期应报错")
	}
}

func TestEvaluateShopGateWeeklyBoundary(t *testing.T) {
	sunday := time.Date(2026, 12, 20, 23, 0, 0, 0, time.Local)
	monday := time.Date(2026, 12, 21, 6, 0, 0, 0, time.Local)
	nextMonday := time.Date(2026, 12, 28, 0, 1, 0, 0, time.Local)

	st := shopGateState{}
	allow, st, token, err := evaluateShopGate(st, "shops", "weekly", sunday)
	if err != nil || !allow || token != "2026-W51" {
		t.Fatalf("首次周日应放行: allow=%v token=%q err=%v", allow, token, err)
	}
	// 同一 ISO 周（周日晚 → 周一早进入新周）应重新放行
	allow, st, token, err = evaluateShopGate(st, "shops", "weekly", monday)
	if err != nil || !allow || token != "2026-W52" {
		t.Fatalf("跨周（周一）应放行: allow=%v token=%q err=%v", allow, token, err)
	}
	// 同一周内再次执行 → 跳过
	allow, st, _, err = evaluateShopGate(st, "shops", "weekly", time.Date(2026, 12, 23, 10, 0, 0, 0, time.Local))
	if err != nil || allow {
		t.Fatalf("同周第二次应跳过: allow=%v err=%v", allow, err)
	}
	// 下周一 → 放行
	allow, st, _, err = evaluateShopGate(st, "shops", "weekly", nextMonday)
	if err != nil || !allow {
		t.Fatalf("下周一应放行: allow=%v err=%v", allow, err)
	}
	// 不同 key 互不影响
	allow, _, _, err = evaluateShopGate(st, "other", "weekly", nextMonday)
	if err != nil || !allow {
		t.Fatalf("不同 key 应放行: allow=%v err=%v", allow, err)
	}
}

func TestEvaluateShopGateDaily(t *testing.T) {
	day1 := time.Date(2026, 12, 21, 8, 0, 0, 0, time.Local)
	day1late := time.Date(2026, 12, 21, 23, 30, 0, 0, time.Local)
	day2 := time.Date(2026, 12, 22, 0, 5, 0, 0, time.Local)

	st := shopGateState{}
	allow, st, _, err := evaluateShopGate(st, "shops", "daily", day1)
	if err != nil || !allow {
		t.Fatalf("首次应放行: allow=%v err=%v", allow, err)
	}
	allow, st, _, err = evaluateShopGate(st, "shops", "daily", day1late)
	if err != nil || allow {
		t.Fatalf("同一天第二次应跳过: allow=%v err=%v", allow, err)
	}
	allow, st, _, err = evaluateShopGate(st, "shops", "daily", day2)
	if err != nil || !allow {
		t.Fatalf("次日应放行: allow=%v err=%v", allow, err)
	}
	// weekly 与 daily 分开记录：同一天 weekly 记录不影响 daily
	st2 := shopGateState{}
	allow, st2, _, _ = evaluateShopGate(st2, "shops", "weekly", day1)
	if !allow {
		t.Fatalf("weekly 首次应放行")
	}
	allow, _, _, _ = evaluateShopGate(st2, "shops", "daily", day1)
	if !allow {
		t.Fatalf("daily 不应被 weekly 记录挡住")
	}
}

func TestShopGateStateFileRoundTrip(t *testing.T) {
	path := filepath.Join(t.TempDir(), "sub", "shop_purchase_state.json")
	if st := loadShopGateState(path); len(st.Weekly) != 0 || len(st.Daily) != 0 {
		t.Fatalf("不存在的文件应为空白状态: %+v", st)
	}

	monday := time.Date(2026, 12, 21, 9, 0, 0, 0, time.Local)
	allow, st, _, err := evaluateShopGate(shopGateState{}, "", "weekly", monday)
	if err != nil || !allow {
		t.Fatalf("首次应放行: %v %v", allow, err)
	}
	if err := saveShopGateState(path, st); err != nil {
		t.Fatalf("保存失败: %v", err)
	}
	loaded := loadShopGateState(path)
	if loaded.Weekly[shopGateDefaultKey] != "2026-W52" {
		t.Fatalf("保存后读回不对: %+v", loaded)
	}
	allow, _, _, err = evaluateShopGate(loaded, "", "weekly", monday)
	if err != nil || allow {
		t.Fatalf("读回后同周应跳过: allow=%v err=%v", allow, err)
	}

	// 损坏文件按空白处理
	if err := os.WriteFile(path, []byte("{not json"), 0o644); err != nil {
		t.Fatal(err)
	}
	if st := loadShopGateState(path); len(st.Weekly) != 0 || len(st.Daily) != 0 {
		t.Fatalf("损坏文件应回落空白: %+v", st)
	}

	// 状态文件不应带非法周期残留
	raw, _ := os.ReadFile(path)
	if strings.Contains(string(raw), "monthly") {
		t.Fatalf("状态文件不应包含非法周期")
	}
}
