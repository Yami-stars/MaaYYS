package main

import "testing"

func TestParseCDBParams(t *testing.T) {
	p, err := parseCDBParams(`{"count":2,"isReward":true}`)
	if err != nil {
		t.Fatalf("parse: %v", err)
	}
	if p.Count != 2 || !p.IsReward {
		t.Fatalf("unexpected: %+v", p)
	}
	if len(p.RewardROI) != 4 || p.RewardDY != 43 || len(p.ContinuePt) != 2 {
		t.Fatalf("defaults not filled: %+v", p)
	}
	if len(p.ClosePt) != 2 || p.ClosePt[0] != 1258 {
		t.Fatalf("close pt: %+v", p.ClosePt)
	}
	if p.Difficulty != 0 || p.DifficultyResetClicks != 15 || len(p.DifficultyMinusPt) != 2 || len(p.DifficultyPlusPt) != 2 {
		t.Fatalf("difficulty defaults: %+v", p)
	}
	pd, err := parseCDBParams(`{"count":1,"isReward":false,"difficulty":1}`)
	if err != nil || pd.Difficulty != 1 {
		t.Fatalf("difficulty parse: %v %+v", err, pd)
	}
	if len(pd.TodayROI) != 4 || len(pd.TodayPt) != 2 || pd.TodayAvatarDX != 124 || pd.TodayAvatarDY != -45 {
		t.Fatalf("today challenge defaults: %+v", pd)
	}
	if _, err := parseCDBParams(`{"count":0}`); err == nil {
		t.Fatalf("count=0 should fail")
	}
}

func TestCDBRewardPopupOpen(t *testing.T) {
	if !cdbRewardPopupOpen("获得奖励 金币 5000 勾玉 5") {
		t.Errorf("获得奖励 should match")
	}
	if !cdbRewardPopupOpen("奖励预览 秦始皇兵马俑 金币 5000 勾玉 5 破碎的符咒") {
		t.Errorf("奖励预览 popup with items should match")
	}
	if cdbRewardPopupOpen("秦始皇兵马俑 难度选择 奖励预览 30 10 挑战数 386 6000") {
		t.Errorf("detail page text (奖励预览 without items) should not match popup")
	}
	if cdbRewardPopupOpen("今日挑战 地域最强 式神录") {
		t.Errorf("main page should not match")
	}
}

func TestClassifyCDB(t *testing.T) {
	cases := []struct {
		text string
		want cdbScreen
	}{
		{"世界排名 小组排名 本次评分 点击屏幕继续", cdbResult},
		{"解锁[地域鬼王·极]难度后可参与玩法", cdbRewardLocked},
		{"限定90回合 点击式神区域进行配置 准备", cdbPrepare},
		{"青海湖 难度选择 奖励预览 队伍预设 挑战 通关录像", cdbDetail},
		{"剩余90回合 自动 7/8", cdbBattle},
		{"今日悬赏地域 每日悬赏奖励 悬赏 热门 最新 征服 收藏", cdbList},
		{"击杀数最多 悬赏 热门 最新 自动回复鬼火减4 尚未挑战", cdbList},
		{"今日挑战 地域最强 式神录", cdbMain},
		{"", cdbUnknown},
	}
	for _, c := range cases {
		if got := classifyCDB(c.text); got != c.want {
			t.Errorf("classifyCDB(%q)=%d want %d", c.text, got, c.want)
		}
	}
}
