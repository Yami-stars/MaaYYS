package main

// ChallengeDungeonBoss：自动地鬼「挑战 count 次」的完整 UI 循环。
//
// 实机采集（docs/实机采集-2026-12-21.md 与视频 2026-12-21_12-10-00.mp4 10:24）：
//   - 起点：地鬼主界面。
//   - 普通地鬼入口（用户 2026-12-22 确认）：主界面左下点「今日挑战」展开面板，
//     面板里列出今天可打的鬼王；点已选定（点亮）的鬼王头像直接进详情页；
//     头像灰色（OCR「未选择」）时回退到 筛选 → 「最新」列表选卡。
//   - 悬赏（极地鬼，isReward=true）：右上筛选图标 → 「今日悬赏地域」列表 →
//     点右侧「悬赏」页签；出现「解锁…后可参与玩法」= 极难度未开启 → 写日志并跳过（用户选 B）；
//     未开启时点筛选图标关列表回主界面。
//   - 进入详情页后设难度（减号×15 归1 再加号×(target-1)）→ 点「挑战」→ 准备界面点「准备」→ 战斗
//     （左下识别到「手动」才点一次切自动，点后复核）→ 结算页「点击屏幕继续」（可能两页）
//     → 回详情页 → 点底部「挑战数」进度条的达摩领奖（弹层可能是「获得奖励」或「奖励预览」，
//     不会自动消失，点弹层外空白关闭）→ 详情页右上 X 回主界面。循环 count 次。
//
// 坐标约定：参数是 1278x720 参考空间（= 客户区 1136x640 × 1.125）。
// 2026-12-21 CHG-2026-12-21-02 阶段 B。

import (
	"encoding/json"
	"fmt"
	"math"
	"strings"
	"time"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
)

const cdbName = "ChallengeDungeonBoss"

type cdbScreen int

const (
	cdbUnknown cdbScreen = iota
	cdbMain
	cdbList
	cdbDetail
	cdbPrepare
	cdbBattle
	cdbResult
	cdbRewardLocked
)

type cdbParams struct {
	Count    int  `json:"count"`
	IsReward bool `json:"isReward"`

	Ref           []int `json:"ref"`
	FilterPt      []int `json:"filter_pt"`       // 主界面筛选图标
	TodayROI      []int `json:"today_roi"`       // 主界面左侧「今日挑战」文字 OCR 区
	TodayPt       []int `json:"today_pt"`        // 「今日挑战」回退点击点（主界面左下角）
	TodayAvatarDX int   `json:"today_avatar_dx"` // 已选鬼王头像中心相对「今日挑战」文字中心的 x 偏移（参考像素）
	TodayAvatarDY int   `json:"today_avatar_dy"` // 同上 y 偏移（负值=在文字上方）
	TabROI        []int `json:"tab_roi"`         // 列表右侧页签区（找「悬赏」/「最新」）
	CardPt        []int `json:"card_pt"`         // 第一张卡片的「挑战」
	DetailBtnROI  []int `json:"detail_btn_roi"`  // 详情页挑战按钮 OCR
	DetailBtnPt   []int `json:"detail_btn_pt"`   // 详情页挑战回退点
	PrepareROI    []int `json:"prepare_roi"`     // 准备界面「准备」按钮 OCR
	PreparePt     []int `json:"prepare_pt"`      // 准备回退点
	AutoPt        []int `json:"auto_pt"`         // 战斗界面 手动/自动 切换点
	ContinuePt    []int `json:"continue_pt"`     // 结算页「点击屏幕继续」回退点
	RewardROI     []int `json:"reward_roi"`      // 详情页底部「挑战数 / 达摩」区
	RewardPt      []int `json:"reward_pt"`       // 达摩回退点（挑战数进度条第一个达摩）
	RewardClosePt []int `json:"reward_close_pt"` // 达摩领奖/预览弹层出现后点这里关闭（弹窗外空白）
	RewardDY      int   `json:"reward_dy"`       // 达摩中心相对下方数字中心的上移量（参考像素）
	RewardWaitMS  int   `json:"reward_wait_ms"`
	ClosePt       []int `json:"close_pt"` // 详情页右上 X

	Difficulty            int   `json:"difficulty"`              // 0=不改；1..10=详情页难度条设到该档
	DifficultyMinusPt     []int `json:"difficulty_minus_pt"`     // 难度条「−」按钮
	DifficultyPlusPt      []int `json:"difficulty_plus_pt"`      // 难度条「＋」按钮
	DifficultyResetClicks int   `json:"difficulty_reset_clicks"` // 先连点「−」归 1 的次数

	StepWaitMS      int  `json:"step_wait_ms"`
	PollMS          int  `json:"poll_ms"`
	BattleTimeoutMS int  `json:"battle_timeout_ms"`
	DryRun          bool `json:"dry_run"`
}

func defaultCDBParams() cdbParams {
	return cdbParams{
		Count:                 1,
		Ref:                   []int{defaultActRefW, defaultActRefH},
		FilterPt:              []int{1121, 40},
		TodayROI:              []int{20, 400, 200, 90},
		TodayPt:               []int{77, 439},
		TodayAvatarDX:         124,
		TodayAvatarDY:         -45,
		TabROI:                []int{1160, 110, 118, 380},
		CardPt:                []int{1120, 276},
		DetailBtnROI:          []int{1020, 480, 258, 160},
		DetailBtnPt:           []int{1155, 552},
		PrepareROI:            []int{1000, 500, 278, 160},
		PreparePt:             []int{1173, 588},
		AutoPt:                []int{64, 662},
		ContinuePt:            []int{640, 693},
		RewardROI:             []int{520, 610, 480, 110},
		RewardPt:              []int{599, 637},
		RewardClosePt:         []int{230, 288},
		RewardDY:              43,
		ClosePt:               []int{1258, 40},
		DifficultyMinusPt:     []int{248, 210},
		DifficultyPlusPt:      []int{449, 208},
		DifficultyResetClicks: 15,
		StepWaitMS:            1800,
		PollMS:                2500,
		BattleTimeoutMS:       300000,
	}
}

func parseCDBParams(raw string) (cdbParams, error) {
	p := defaultCDBParams()
	if strings.TrimSpace(raw) != "" {
		if err := json.Unmarshal([]byte(raw), &p); err != nil {
			return p, err
		}
	}
	if p.Count <= 0 {
		return p, fmt.Errorf("count 必须为正整数")
	}
	def := defaultCDBParams()
	fix2 := func(v []int, d []int) []int {
		if len(v) != 2 {
			return d
		}
		return v
	}
	fix4 := func(v []int, d []int) []int {
		if len(v) != 4 {
			return d
		}
		return v
	}
	p.Ref = fix2(p.Ref, def.Ref)
	p.FilterPt = fix2(p.FilterPt, def.FilterPt)
	p.TodayROI = fix4(p.TodayROI, def.TodayROI)
	p.TodayPt = fix2(p.TodayPt, def.TodayPt)
	if p.TodayAvatarDX == 0 {
		p.TodayAvatarDX = def.TodayAvatarDX
	}
	if p.TodayAvatarDY == 0 {
		p.TodayAvatarDY = def.TodayAvatarDY
	}
	p.TabROI = fix4(p.TabROI, def.TabROI)
	p.CardPt = fix2(p.CardPt, def.CardPt)
	p.DetailBtnROI = fix4(p.DetailBtnROI, def.DetailBtnROI)
	p.DetailBtnPt = fix2(p.DetailBtnPt, def.DetailBtnPt)
	p.PrepareROI = fix4(p.PrepareROI, def.PrepareROI)
	p.PreparePt = fix2(p.PreparePt, def.PreparePt)
	p.AutoPt = fix2(p.AutoPt, def.AutoPt)
	p.ContinuePt = fix2(p.ContinuePt, def.ContinuePt)
	p.RewardROI = fix4(p.RewardROI, def.RewardROI)
	p.RewardPt = fix2(p.RewardPt, def.RewardPt)
	p.RewardClosePt = fix2(p.RewardClosePt, def.RewardClosePt)
	p.ClosePt = fix2(p.ClosePt, def.ClosePt)
	p.DifficultyMinusPt = fix2(p.DifficultyMinusPt, def.DifficultyMinusPt)
	p.DifficultyPlusPt = fix2(p.DifficultyPlusPt, def.DifficultyPlusPt)
	if p.Difficulty < 0 {
		p.Difficulty = 0
	}
	if p.Difficulty > 10 {
		p.Difficulty = 10
	}
	if p.DifficultyResetClicks <= 0 {
		p.DifficultyResetClicks = def.DifficultyResetClicks
	}
	if p.RewardDY <= 0 {
		p.RewardDY = def.RewardDY
	}
	if p.RewardWaitMS <= 0 {
		p.RewardWaitMS = 2500
	}
	if p.StepWaitMS <= 0 {
		p.StepWaitMS = def.StepWaitMS
	}
	if p.PollMS <= 0 {
		p.PollMS = def.PollMS
	}
	if p.BattleTimeoutMS <= 0 {
		p.BattleTimeoutMS = def.BattleTimeoutMS
	}
	return p, nil
}

// classifyCDB 根据整屏 OCR 文本判断当前处于哪个界面。
func classifyCDB(text string) cdbScreen {
	t := normalizeOCRText(text)
	if t == "" {
		return cdbUnknown
	}
	has := func(kw string) bool { return strings.Contains(t, normalizeOCRText(kw)) }
	// 1) 结算/继续页
	if has("点击屏幕继续") || has("本次通关时间") || has("再次挑战") {
		return cdbResult
	}
	// 2) 悬赏页签未解锁提示
	if has("后可参与玩法") || has("解锁[地域鬼王") || has("解锁【地域鬼王") {
		return cdbRewardLocked
	}
	// 3) 准备界面（有「准备」且有御魂/点击式神区域；战斗界面没有）
	if has("准备") && (has("御魂") || has("点击式神区域") || has("点击式神")) {
		return cdbPrepare
	}
	// 4) 详情页（「难度选择」「奖励预览」等特征；必须先于战斗判断）
	if has("难度选择") || has("奖励预览") || has("队伍预设") || (has("挑战") && has("通关录像")) {
		return cdbDetail
	}
	// 5) 悬赏列表（必须在战斗之前判断：列表卡片词条含「自动回复鬼火」，会被误判成战斗）
	if has("今日悬赏地域") || has("击杀数最多") || (has("悬赏") && has("热门") && has("最新")) {
		return cdbList
	}
	// 6) 战斗界面
	if has("手动") || has("自动") || has("特殊机制") || has("回合") {
		return cdbBattle
	}
	// 7) 地鬼主界面
	if has("今日挑战") || has("地域最强") || has("集结地") {
		return cdbMain
	}
	return cdbUnknown
}

type cdbFrame struct {
	scene *actScene
	lines []ocrItem
	text  string
}

func cdbGrab(ctx *maa.Context, p cdbParams) (*cdbFrame, error) {
	scene, err := grabActScene(ctx, p.Ref)
	if err != nil {
		return nil, err
	}
	full := []int{0, 0, p.Ref[0], p.Ref[1]}
	lines, _ := ocrScene(ctx, scene, full, 0.3)
	return &cdbFrame{scene: scene, lines: lines, text: joinOCRText(lines)}, nil
}

func cdbPoint(s *actScene, pt []int) (int32, int32) {
	if s == nil || len(pt) < 2 {
		return 0, 0
	}
	x := s.ox + int(math.Round(float64(pt[0])*s.sx))
	y := s.oy + int(math.Round(float64(pt[1])*s.sy))
	return int32(x), int32(y)
}

func cdbTapPt(ctx *maa.Context, f *cdbFrame, pt []int) bool {
	x, y := cdbPoint(f.scene, pt)
	return tap(ctx, x, y)
}

func ocrLineCenter(it ocrItem) (int32, int32) {
	return int32(it.Box.X() + it.Box.Width()/2), int32(it.Box.Y() + it.Box.Height()/2)
}

// cdbTapTextOrPoint 先在 roi 里 OCR 找文字点击，找不到再点 fallback 点。
func cdbTapTextOrPoint(ctx *maa.Context, f *cdbFrame, roi []int, text string, fallback []int) bool {
	if lines, ok := ocrScene(ctx, f.scene, roi, 0.3); ok {
		if it, found := pickOCRLine(lines, text); found {
			x, y := ocrLineCenter(it)
			return tap(ctx, x, y)
		}
	}
	return cdbTapPt(ctx, f, fallback)
}

func clipText(s string, n int) string {
	r := []rune(s)
	if len(r) <= n {
		return s
	}
	return string(r[:n])
}

// cdbEnsureList 确保处在「今日悬赏地域」列表界面（必要时关闭详情页或点筛选打开）。
func cdbEnsureList(ctx *maa.Context, p cdbParams) (*cdbFrame, bool) {
	f, err := cdbGrab(ctx, p)
	if err != nil {
		logf("%s: 截图失败: %v", cdbName, err)
		return nil, false
	}
	sc := classifyCDB(f.text)
	if sc == cdbList {
		return f, true
	}
	if sc == cdbDetail {
		logf("%s: 当前在详情页，点右上 X 关闭", cdbName)
		cdbTapPt(ctx, f, p.ClosePt)
		sleepMS(p.StepWaitMS)
		f, err = cdbGrab(ctx, p)
		if err != nil {
			logf("%s: 截图失败: %v", cdbName, err)
			return nil, false
		}
		sc = classifyCDB(f.text)
		if sc == cdbList {
			return f, true
		}
	}
	if sc == cdbMain || sc == cdbUnknown {
		logf("%s: 点筛选图标打开今日悬赏地域列表", cdbName)
		cdbTapPt(ctx, f, p.FilterPt)
		sleepMS(p.StepWaitMS)
		f, err = cdbGrab(ctx, p)
		if err != nil {
			logf("%s: 截图失败: %v", cdbName, err)
			return nil, false
		}
		sc = classifyCDB(f.text)
	}
	if sc != cdbList && sc != cdbRewardLocked {
		logf("%s: 未能打开悬赏列表（界面=%d）OCR=%s", cdbName, sc, clipText(f.text, 120))
		return f, false
	}
	return f, true
}

// cdbEnsureMain 确保处在地域鬼王主界面（必要时关掉详情页右上 X 或列表面板）。
func cdbEnsureMain(ctx *maa.Context, p cdbParams) (*cdbFrame, bool) {
	f, err := cdbGrab(ctx, p)
	if err != nil {
		logf("%s: 截图失败: %v", cdbName, err)
		return nil, false
	}
	for i := 0; i < 3; i++ {
		sc := classifyCDB(f.text)
		if sc == cdbMain {
			return f, true
		}
		switch sc {
		case cdbDetail:
			logf("%s: 当前在详情页，点右上 X 关闭回主界面", cdbName)
			cdbTapPt(ctx, f, p.ClosePt)
		case cdbList, cdbRewardLocked:
			logf("%s: 当前在今日悬赏地域列表，点筛选图标关闭回主界面", cdbName)
			cdbTapPt(ctx, f, p.FilterPt)
		default:
			logf("%s: 不在可回主界面的界面（界面=%d）OCR=%s", cdbName, sc, clipText(f.text, 100))
			return f, false
		}
		sleepMS(p.StepWaitMS)
		f, err = cdbGrab(ctx, p)
		if err != nil {
			return nil, false
		}
	}
	if classifyCDB(f.text) != cdbMain {
		logf("%s: 未能回到地域鬼王主界面 OCR=%s", cdbName, clipText(f.text, 100))
		return f, false
	}
	return f, true
}

// cdbEnterByToday 普通地鬼入口（用户确认）：主界面点左下「今日挑战」展开面板，
// 面板里列出今天可打的鬼王；点已选定（点亮）的鬼王头像直接进详情页。
// 面板头像位置 = 「今日挑战」文字中心 + (today_avatar_dx, today_avatar_dy)。
// 面板显示「未选择」（头像灰、不可点）或点击后未进详情时返回 false，由调用方回落筛选列表。
func cdbEnterByToday(ctx *maa.Context, p cdbParams) (*cdbFrame, bool) {
	f, ok := cdbEnsureMain(ctx, p)
	if !ok {
		return nil, false
	}
	if classifyCDB(f.text) == cdbDetail {
		return f, true
	}
	logf("%s: 点「今日挑战」展开今日可打鬼王面板", cdbName)
	clicked := false
	if lines, ok2 := ocrScene(ctx, f.scene, p.TodayROI, 0.3); ok2 {
		if it, found := pickOCRLine(lines, "今日挑战"); found {
			x, y := ocrLineCenter(it)
			clicked = tap(ctx, x, y)
		}
	}
	if !clicked {
		logf("%s: 未 OCR 到「今日挑战」，点回退点 (%d,%d)", cdbName, p.TodayPt[0], p.TodayPt[1])
		cdbTapPt(ctx, f, p.TodayPt)
	}
	sleepMS(p.StepWaitMS)
	f, err := cdbGrab(ctx, p)
	if err != nil {
		return nil, false
	}
	norm := normalizeOCRText(f.text)
	if strings.Contains(norm, "未选择") {
		logf("%s: 今日挑战面板显示「未选择」鬼王（头像为灰），改走筛选列表", cdbName)
		return f, false
	}
	// 以画面上的「今日挑战」文字为锚点算头像中心
	ax, ay := cdbPoint(f.scene, p.TodayPt)
	if lines, ok2 := ocrScene(ctx, f.scene, p.TodayROI, 0.3); ok2 {
		if it, found := pickOCRLine(lines, "今日挑战"); found {
			cx, cy := ocrLineCenter(it)
			ax = cx + int32(math.Round(float64(p.TodayAvatarDX)*f.scene.sx))
			ay = cy + int32(math.Round(float64(p.TodayAvatarDY)*f.scene.sy))
		} else {
			ax += int32(math.Round(float64(p.TodayAvatarDX) * f.scene.sx))
			ay += int32(math.Round(float64(p.TodayAvatarDY) * f.scene.sy))
		}
	} else {
		ax += int32(math.Round(float64(p.TodayAvatarDX) * f.scene.sx))
		ay += int32(math.Round(float64(p.TodayAvatarDY) * f.scene.sy))
	}
	logf("%s: 点今日挑战面板里的已选鬼王头像 (%d,%d)", cdbName, ax, ay)
	tap(ctx, ax, ay)
	sleepMS(p.StepWaitMS)
	f, err = cdbGrab(ctx, p)
	if err != nil {
		return nil, false
	}
	if classifyCDB(f.text) != cdbDetail {
		logf("%s: 点头像后未进入详情页 OCR=%s", cdbName, clipText(f.text, 100))
		// 面板可能还开着，再点一次今日挑战收起，方便回退到列表流程
		if lines, ok2 := ocrScene(ctx, f.scene, p.TodayROI, 0.3); ok2 {
			if it, found := pickOCRLine(lines, "今日挑战"); found {
				x, y := ocrLineCenter(it)
				tap(ctx, x, y)
				sleepMS(600)
			}
		}
		return nil, false
	}
	return f, true
}

// cdbBattleWait 等战斗到结算：识别到「手动」时点一次自动，点后复核，避免把「自动」误判后切回手动。
func cdbBattleWait(ctx *maa.Context, p cdbParams) (*cdbFrame, bool) {
	deadline := time.Now().Add(time.Duration(p.BattleTimeoutMS) * time.Millisecond)
	var lastAutoTap time.Time
	for time.Now().Before(deadline) {
		f, err := cdbGrab(ctx, p)
		if err != nil {
			sleepMS(p.PollMS)
			continue
		}
		sc := classifyCDB(f.text)
		if sc == cdbResult {
			return f, true
		}
		if sc == cdbDetail {
			logf("%s: 已回到详情页（未出现结算页）", cdbName)
			return f, true
		}
		if sc == cdbBattle && strings.Contains(f.text, "手动") {
			if time.Since(lastAutoTap) > 1500*time.Millisecond {
				cdbTapPt(ctx, f, p.AutoPt)
				lastAutoTap = time.Now()
				logf("%s: 战斗为手动，点自动", cdbName)
				sleepMS(900)
				continue
			}
		}
		sleepMS(p.PollMS)
	}
	logf("%s: 等待战斗结算超时(%dms)", cdbName, p.BattleTimeoutMS)
	return nil, false
}

// cdbSettle 在结算/奖励页连点「点击屏幕继续」，直到回到详情页/列表/主界面。
func cdbSettle(ctx *maa.Context, p cdbParams) (*cdbFrame, bool) {
	for i := 0; i < 8; i++ {
		f, err := cdbGrab(ctx, p)
		if err != nil {
			sleepMS(800)
			continue
		}
		if strings.Contains(f.text, "点击屏幕继续") {
			if it, ok := pickOCRLine(f.lines, "点击屏幕继续"); ok {
				x, y := ocrLineCenter(it)
				logf("%s: 点点击屏幕继续 (%d,%d)", cdbName, x, y)
				tap(ctx, x, y)
			} else {
				logf("%s: 点点击屏幕继续（回退点）", cdbName)
				cdbTapPt(ctx, f, p.ContinuePt)
			}
			sleepMS(p.StepWaitMS)
			continue
		}
		sc := classifyCDB(f.text)
		if sc == cdbDetail || sc == cdbList || sc == cdbMain {
			return f, true
		}
		sleepMS(1000)
	}
	logf("%s: 结算页处理超时", cdbName)
	return nil, false
}

// cdbRewardPopupOpen 判断当前帧是否是点达摩后弹出的奖励浮层。
// 实测弹层标题可能是「获得奖励」（视频里已达标可领取）或「奖励预览」（挑战数未到 6000 档，只展示）；
// 详情页本身也有「奖励预览」文字，所以必须同时看到弹层里的物品词才认。
func cdbRewardPopupOpen(text string) bool {
	t := normalizeOCRText(text)
	if strings.Contains(t, "获得奖励") {
		return true
	}
	if strings.Contains(t, "奖励预览") && (strings.Contains(t, "金币") || strings.Contains(t, "勾玉") || strings.Contains(t, "符咒")) {
		return true
	}
	return false
}

// cdbClaimReward 在详情页底部挑战数进度条上点达摩领奖，点任意一个即可。
// 实测（2026-12-22）：点达摩后弹出居中的奖励浮层，不会自动消失，要点弹层外空白关闭；
// 标题可能是「获得奖励」或「奖励预览」（挑战数未到门槛时）。关闭后再让上层点详情页 X。
func cdbClaimReward(ctx *maa.Context, p cdbParams) {
	f, err := cdbGrab(ctx, p)
	if err != nil {
		return
	}
	var tx, ty int32
	found := false
	if lines, ok := ocrScene(ctx, f.scene, p.RewardROI, 0.3); ok {
		for _, it := range lines {
			t := normalizeOCRText(it.Text)
			if strings.Contains(t, "6000") || strings.Contains(t, "12000") || strings.Contains(t, "20000") {
				cx, cy := ocrLineCenter(it)
				tx = cx
				ty = cy - int32(math.Round(float64(p.RewardDY)*f.scene.sy))
				found = true
				break
			}
		}
	}
	if found {
		logf("%s: 点挑战数达摩领奖 (%d,%d)", cdbName, tx, ty)
		tap(ctx, tx, ty)
	} else {
		logf("%s: 未识别到达摩下方数字，点回退点领奖", cdbName)
		cdbTapPt(ctx, f, p.RewardPt)
	}
	deadline := time.Now().Add(time.Duration(p.RewardWaitMS) * time.Millisecond)
	seen := false
	for time.Now().Before(deadline) {
		sleepMS(350)
		nf, err := cdbGrab(ctx, p)
		if err != nil {
			continue
		}
		if cdbRewardPopupOpen(nf.text) {
			seen = true
			continue
		}
		if seen {
			logf("%s: 达摩奖励浮层已自行消失", cdbName)
			return
		}
	}
	if !seen {
		logf("%s: 点达摩后未识别到奖励浮层（获得奖励/奖励预览）", cdbName)
		return
	}
	// 浮层还在：点弹层外空白关闭（不点屏幕中央，避免误触弹层内物品）
	nf, err := cdbGrab(ctx, p)
	if err == nil && cdbRewardPopupOpen(nf.text) {
		cdbTapPt(ctx, nf, p.RewardClosePt)
		sleepMS(900)
		chk, e := cdbGrab(ctx, p)
		if e == nil {
			if cdbRewardPopupOpen(chk.text) {
				logf("%s: 点空白后奖励浮层仍在", cdbName)
			} else {
				logf("%s: 达摩奖励浮层已关闭（点空白）", cdbName)
			}
		}
	}
}

const (
	cdbRoundFail = 0
	cdbRoundOK   = 1
	cdbRoundSkip = 2
)

// cdbSetDifficulty 把详情页左上「难度选择」滑条设到 p.Difficulty 档：
// 先连点减号归 1（实测 1 档再点不会再降），再点加号 (target-1) 次。
// 坐标（ref）：减号 (248,210)、加号 (449,208)（= 截图 215,182 / 390,180）。
func cdbSetDifficulty(ctx *maa.Context, p cdbParams) {
	f, err := cdbGrab(ctx, p)
	if err != nil {
		logf("%s: 设难度前截图失败: %v", cdbName, err)
		return
	}
	mx, my := cdbPoint(f.scene, p.DifficultyMinusPt)
	for i := 0; i < p.DifficultyResetClicks; i++ {
		tap(ctx, mx, my)
		sleepMS(220)
	}
	n := p.Difficulty - 1
	if n > 0 {
		px, py := cdbPoint(f.scene, p.DifficultyPlusPt)
		for i := 0; i < n; i++ {
			tap(ctx, px, py)
			sleepMS(260)
		}
	}
	sleepMS(400)
	logf("%s: 难度已设为 %d 档（减号×%d 归1 后加号×%d）", cdbName, p.Difficulty, p.DifficultyResetClicks, n)
}

// cdbOpenDetail 进入鬼王详情页。
// 返回 status: cdbRoundOK=已到详情页；cdbRoundSkip=极难度未开启跳过；cdbRoundFail=失败。
func cdbOpenDetail(ctx *maa.Context, p cdbParams) (*cdbFrame, int) {
	if !p.IsReward {
		// 普通地鬼（用户确认）：主界面 →「今日挑战」面板 → 点已选定鬼王头像
		if f, ok := cdbEnterByToday(ctx, p); ok {
			return f, cdbRoundOK
		}
		logf("%s: 今日挑战入口未成功，回退筛选列表选卡", cdbName)
		f, ok := cdbEnsureList(ctx, p)
		if !ok {
			return nil, cdbRoundFail
		}
		return cdbTapCardToDetail(ctx, p, cdbPickLatestTab(ctx, p, f))
	}
	// 悬赏（极地鬼）：列表 → 悬赏页签 → 未解锁则跳过 → 点卡片
	f, ok := cdbEnsureList(ctx, p)
	if !ok {
		return nil, cdbRoundFail
	}
	if tab, tok := ocrScene(ctx, f.scene, p.TabROI, 0.3); tok {
		if it, found := pickOCRLine(tab, "悬赏"); found {
			x, y := ocrLineCenter(it)
			logf("%s: 点悬赏页签 (%d,%d)", cdbName, x, y)
			tap(ctx, x, y)
			sleepMS(p.StepWaitMS)
			if nf, err := cdbGrab(ctx, p); err == nil {
				f = nf
			}
		}
	}
	if classifyCDB(f.text) == cdbRewardLocked {
		logf("%s: 极难度未开启，跳过悬赏挑战", cdbName)
		// 关掉今日悬赏地域列表面板，回到地鬼主界面，避免后续 导航-庭院 卡在列表页
		if nf, err := cdbGrab(ctx, p); err == nil {
			cdbTapPt(ctx, nf, p.FilterPt)
			sleepMS(p.StepWaitMS)
		}
		return nil, cdbRoundSkip
	}
	return cdbTapCardToDetail(ctx, p, f)
}

// cdbPickLatestTab 在今日悬赏地域列表切到「最新」页签并返回新帧。
func cdbPickLatestTab(ctx *maa.Context, p cdbParams, f *cdbFrame) *cdbFrame {
	if tab, tok := ocrScene(ctx, f.scene, p.TabROI, 0.3); tok {
		if it, found := pickOCRLine(tab, "最新"); found {
			x, y := ocrLineCenter(it)
			logf("%s: 点「最新」页签 (%d,%d)", cdbName, x, y)
			tap(ctx, x, y)
			sleepMS(p.StepWaitMS)
			if nf, err := cdbGrab(ctx, p); err == nil {
				return nf
			}
		}
	}
	return f
}

// cdbTapCardToDetail 在列表点第一张卡片并确认进入详情页。
func cdbTapCardToDetail(ctx *maa.Context, p cdbParams, f *cdbFrame) (*cdbFrame, int) {
	logf("%s: 点列表卡片挑战 (%d,%d)", cdbName, p.CardPt[0], p.CardPt[1])
	cdbTapPt(ctx, f, p.CardPt)
	sleepMS(p.StepWaitMS)
	nf, err := cdbGrab(ctx, p)
	if err != nil {
		return nil, cdbRoundFail
	}
	if classifyCDB(nf.text) != cdbDetail {
		logf("%s: 点卡片后未进入详情页 OCR=%s", cdbName, clipText(nf.text, 100))
		return nil, cdbRoundFail
	}
	return nf, cdbRoundOK
}

// cdbOneRound 完成一次挑战。
func cdbOneRound(ctx *maa.Context, p cdbParams) int {
	f, st := cdbOpenDetail(ctx, p)
	if st != cdbRoundOK {
		return st
	}
	if p.Difficulty > 0 {
		cdbSetDifficulty(ctx, p)
		if nf, err := cdbGrab(ctx, p); err == nil {
			f = nf
		}
	}
	if !cdbTapTextOrPoint(ctx, f, p.DetailBtnROI, "挑战", p.DetailBtnPt) {
		logf("%s: 点详情页挑战失败", cdbName)
		return cdbRoundFail
	}
	logf("%s: 点详情页挑战", cdbName)
	sleepMS(p.StepWaitMS)
	nf, err := cdbGrab(ctx, p)
	if err != nil {
		return cdbRoundFail
	}
	f = nf
	if classifyCDB(f.text) != cdbPrepare {
		// 刚点完可能还在过渡/有跑马灯，等最多 8 秒再判定
		waitUntil := time.Now().Add(8 * time.Second)
		for time.Now().Before(waitUntil) && classifyCDB(f.text) != cdbPrepare {
			sleepMS(700)
			if nf, e := cdbGrab(ctx, p); e == nil {
				f = nf
			}
		}
	}
	if classifyCDB(f.text) != cdbPrepare {
		logf("%s: 未进入准备界面 OCR=%s", cdbName, clipText(f.text, 100))
		return cdbRoundFail
	}
	if !cdbTapTextOrPoint(ctx, f, p.PrepareROI, "准备", p.PreparePt) {
		logf("%s: 点击准备失败", cdbName)
		return cdbRoundFail
	}
	logf("%s: 点准备进入战斗", cdbName)
	sleepMS(p.StepWaitMS)
	if _, ok := cdbBattleWait(ctx, p); !ok {
		return cdbRoundFail
	}
	nf2, ok := cdbSettle(ctx, p)
	if !ok {
		return cdbRoundFail
	}
	f = nf2
	if classifyCDB(f.text) == cdbDetail {
		cdbClaimReward(ctx, p)
		if nf, err := cdbGrab(ctx, p); err == nil {
			f = nf
		}
	}
	if classifyCDB(f.text) == cdbDetail {
		cdbTapPt(ctx, f, p.ClosePt)
		logf("%s: 关闭鬼王详情页", cdbName)
		sleepMS(p.StepWaitMS)
	}
	return cdbRoundOK
}

// runChallengeDungeonBoss 是 actChallengeDungeonBoss 的真实实现。
func runChallengeDungeonBoss(ctx *maa.Context, arg *maa.CustomActionArg) bool {
	p, err := parseCDBParams(arg.CustomActionParam)
	if err != nil {
		logf("%s: 参数解析失败: %v", cdbName, err)
		return false
	}
	logf("%s: 开始地鬼挑战 count=%d isReward=%v difficulty=%d dry_run=%v", cdbName, p.Count, p.IsReward, p.Difficulty, p.DryRun)
	if p.DryRun {
		logf("%s: dry_run 不实际点击", cdbName)
		return true
	}
	for i := 0; i < p.Count; i++ {
		logf("%s: 第 %d/%d 次挑战", cdbName, i+1, p.Count)
		switch cdbOneRound(ctx, p) {
		case cdbRoundSkip:
			return true
		case cdbRoundFail:
			logf("%s: 第 %d 次挑战失败，停止", cdbName, i+1)
			return false
		}
	}
	logf("%s: 全部 %d 次挑战完成", cdbName, p.Count)
	return true
}
