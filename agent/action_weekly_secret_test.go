package main

import (
	"testing"
	"time"
)

func TestParseWSParams(t *testing.T) {
	p, err := parseWSParams("")
	if err != nil {
		t.Fatalf("empty params: %v", err)
	}
	if p.MaxFails != 3 || p.MaxRounds != 40 {
		t.Errorf("defaults wrong: fails=%d rounds=%d", p.MaxFails, p.MaxRounds)
	}
	if p.DoShare == nil || !*p.DoShare {
		t.Errorf("do_share should default true")
	}
	if p.ChallengePt[0] != 1160 || p.ChallengePt[1] != 585 {
		t.Errorf("ChallengePt default = %v", p.ChallengePt)
	}

	p2, err := parseWSParams(`{"max_fails":2,"do_share":false,"challenge_pt":[1,2],"ref":[100,200]}`)
	if err != nil {
		t.Fatalf("override: %v", err)
	}
	if p2.MaxFails != 2 || *p2.DoShare || p2.ChallengePt[0] != 1 || p2.Ref[1] != 200 {
		t.Errorf("override not applied: %+v", p2)
	}
	// 不合法长度回退默认
	if p2.PreparePt[0] != 1173 {
		t.Errorf("PreparePt should fall back to default: %v", p2.PreparePt)
	}
}

func TestWeeklySecretRotation(t *testing.T) {
	d := func(y, m, dd int) time.Time { return time.Date(y, time.Month(m), dd, 10, 0, 0, 0, time.Local) }
	cases := []struct {
		day  time.Time
		boss string
		mode string
	}{
		{d(2026, 12, 21), "镰鼬", "百战"},
		{d(2026, 12, 27), "镰鼬", "百战"}, // 周日仍属本周
		{d(2026, 12, 28), "妖刀", "竞速"},
		{d(2027, 1, 4), "河童", "竞速"},
		{d(2027, 1, 11), "荒川", "百战"},
		{d(2027, 3, 1), "镰鼬", "百战"}, // 10 周后回到镰鼬
	}
	for _, c := range cases {
		r := weeklySecretRotation(c.day)
		if r.Boss != c.boss || r.Mode != c.mode {
			t.Errorf("rotation(%s) = %s/%s, want %s/%s", c.day.Format("2006-01-02"), r.Boss, r.Mode, c.boss, c.mode)
		}
	}
	if weeklySecretRotation(d(2026, 12, 21)).Miwen != "夏之风物诗" {
		t.Errorf("miwen name should be 夏之风物诗")
	}
}

func TestClassifyWS(t *testing.T) {
	cases := []struct {
		text string
		want wsScreen
	}{
		// 百战主界面（实机 61_baizhan.png 文本摘录）
		{"首次 未通关 未解锁 式神录 挑战 排行 尚未通关", wsMain},
		// 全通关主界面（86）
		{"已获得 挑战 排行 通关式神5种", wsMain},
		// 准备界面（63）
		{"蛇魔攻击扣除鬼火 怪物回合内抵挡伤害 加成 御魂 准备 点击式神区域进行配置", wsPrepare},
		// 战斗（68）
		{"蛇魔攻击扣除鬼火 特殊机制 怪物回合内抵挡伤害 10 手动 3/8", wsBattle},
		// 1~9 层胜利结算（80）
		{"胜利 本次通关时间 00:26 点击屏幕继续", wsResult},
		// 失败结算（OCR 把失败读成夫败）
		{"夫败 再次挑战 点击屏幕继续 提升自己战斗力", wsResult},
		// 第 10 层特殊结算页（83）
		{"排名 未上榜 通关阵容 通关式神种类 本次通关时间 01:15 分享 +70 +50", wsFinal},
		// 分享面板（图2）
		{"最佳纪录 5 未上榜 每周首次 微信 朋友圈 小红书 微博", wsSharePanel},
		// 空
		{"", wsUnknown},
	}
	for _, c := range cases {
		if got := classifyWS(c.text); got != c.want {
			t.Errorf("classifyWS(%q) = %d, want %d", c.text, got, c.want)
		}
	}
}

func TestWSManualWait(t *testing.T) {
	for i := 0; i < 50; i++ {
		w := wsManualWaitMS(15000, 2500)
		if w < 12500 || w > 17500 {
			t.Fatalf("wait %d out of [12500,17500]", w)
		}
	}
	if wsManualWaitMS(15000, 0) != 15000 {
		t.Errorf("no jitter should return wait")
	}
	if p, _ := parseWSParams(""); p.ManualWaitMS != 15000 || p.ManualJitterMS != 2500 {
		t.Errorf("manual wait defaults wrong: %d/%d", p.ManualWaitMS, p.ManualJitterMS)
	}
}

func TestWSFailAndAllClear(t *testing.T) {
	if !wsIsFailText("夫败 再次挑战 提升自己战斗力") {
		t.Errorf("should detect failure")
	}
	if wsIsFailText("胜利 本次通关时间 00:26 点击屏幕继续") {
		t.Errorf("victory must not be failure")
	}
	if wsAllClear("尚未通关 挑战 排行") {
		t.Errorf("尚未通关 must not be all clear")
	}
	if wsAllClear("未通关 挑战 排行") {
		t.Errorf("未通关 must not be all clear")
	}
	if !wsAllClear("已获得 挑战 排行 通关式神5种") {
		t.Errorf("should be all clear")
	}
}
