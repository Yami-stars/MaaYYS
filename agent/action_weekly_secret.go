package main

// WeeklySecret：周秘闻（百战 / 竞速）挑战循环与分享。
//
// 实机采集（docs/实机采集-2026-12-21.md 一之七 / 一之八，用户 2026-12-22 补充）：
//   - 起点：周秘闻界面（秘闻副本列表第一项 → 进入；界面左上标题「秘闻副本」，右下「挑战」）。
//   - 开启判定：层列表滚到底，第 10 层皮肤标「首次」= 未获取 = 未开启 → 日志「未开启XXXX秘闻」并跳过。
//   - 挑战循环：挑战 → 准备 → 战斗（连续 2 帧识别到「手动」后先等 15s±2.5s 让玩家调整技能施法，
//     再点一次切自动）→ 结算：
//       1~9 层胜利页 / 失败页都有「点击屏幕继续」；失败页还带「再次挑战」「提升…」字样
//       （OCR 常把「失败」认成「夫败」）；第 10 层胜利是特殊结算页（排名 / 通关阵容 /
//       本次通关时间 / 分享），没有「点击屏幕继续」，要点画面中间退出，且绝不点「分享」。
//     失败连续 3 次即停止；全部层数通关（没有「未通关 / 尚未通关」）即结束。
//   - 分享（用户 2026-12-22）：周秘闻界面底部「分享」→ 分享面板（最佳纪录 / 未上榜 /
//     每周首次 勾玉×20 / 底部 朋友圈 微信 …）。面板出现「每周首次」时点「微信」，
//     然后在空白处点，直到弹出奖励；没有「每周首次」就关掉面板。
//
// 坐标约定：参数是 1278x720 参考空间（= 客户区 1136x640 × 1.125）。
// 2026-12-22 CHG-2026-12-21-02 阶段 D。

import (
	"encoding/json"
	"math/rand"
	"strings"
	"time"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
)

const wsName = "WeeklySecret"

type wsParams struct {
	MiwenName string `json:"miwen_name"` // 可选：覆盖轮换表推算的式神名（日志用）
	MaxFails  int    `json:"max_fails"`  // 连续失败上限，默认 3
	MaxRounds int    `json:"max_rounds"` // 循环上限（防死循环），默认 40
	DoShare   *bool  `json:"do_share"`   // 是否执行每周首次分享，默认 true

	Ref []int `json:"ref"`

	ChallengeROI   []int `json:"challenge_roi"` // 主界面「挑战」OCR 区
	ChallengePt    []int `json:"challenge_pt"`  // 挑战回退点
	PrepareROI     []int `json:"prepare_roi"`
	PreparePt      []int `json:"prepare_pt"`
	AutoPt         []int `json:"auto_pt"`          // 战斗界面 手动/自动 切换点
	ManualWaitMS   int   `json:"manual_wait_ms"`   // 识别到手动后等待多少毫秒再点自动（玩家调整技能施法）
	ManualJitterMS int   `json:"manual_jitter_ms"` // 等待时间随机浮动 ± 毫秒（防检测脚本）
	ContinuePt     []int `json:"continue_pt"`
	MidPt          []int `json:"mid_pt"`   // 第 10 层结算页退出点（画面中间）
	ListROI        []int `json:"list_roi"` // 层列表区（找「首次」）
	ScrollFrom     []int `json:"scroll_from"`
	ScrollTo       []int `json:"scroll_to"`

	ShareROI  []int `json:"share_roi"`  // 主界面「分享」按钮 OCR 区
	SharePt   []int `json:"share_pt"`   // 分享按钮回退点
	WeChatROI []int `json:"wechat_roi"` // 分享面板底部按钮区（找「微信」）
	WeChatPt  []int `json:"wechat_pt"`  // 微信按钮回退点
	BlankPt   []int `json:"blank_pt"`   // 分享面板空白处点击点

	ShareWaitMS     int  `json:"share_wait_ms"`
	ShareMaxTries   int  `json:"share_max_tries"`
	StepWaitMS      int  `json:"step_wait_ms"`
	PollMS          int  `json:"poll_ms"`
	BattleTimeoutMS int  `json:"battle_timeout_ms"`
	DryRun          bool `json:"dry_run"`
}

func defaultWSParams() wsParams {
	v := true
	return wsParams{
		MaxFails:        3,
		MaxRounds:       40,
		DoShare:         &v,
		Ref:             []int{defaultActRefW, defaultActRefH},
		ChallengeROI:    []int{1085, 540, 190, 120},
		ChallengePt:     []int{1160, 585},
		PrepareROI:      []int{1000, 500, 278, 160},
		PreparePt:       []int{1173, 588},
		AutoPt:          []int{64, 662},
		ManualWaitMS:    15000,
		ManualJitterMS:  2500,
		ContinuePt:      []int{640, 693},
		MidPt:           []int{630, 360},
		ListROI:         []int{0, 100, 500, 620},
		ScrollFrom:      []int{371, 619},
		ScrollTo:        []int{371, 203},
		ShareROI:        []int{830, 570, 220, 110},
		SharePt:         []int{920, 620},
		WeChatROI:       []int{680, 610, 300, 110},
		WeChatPt:        []int{807, 664},
		BlankPt:         []int{1125, 169}, // 弹窗/面板外的空白（ref）：可关二维码弹窗，再点关分享面板
		ShareWaitMS:     2500,
		ShareMaxTries:   6,
		StepWaitMS:      1800,
		PollMS:          2500,
		BattleTimeoutMS: 300000,
	}
}

func parseWSParams(raw string) (wsParams, error) {
	p := defaultWSParams()
	if strings.TrimSpace(raw) != "" {
		if err := json.Unmarshal([]byte(raw), &p); err != nil {
			return p, err
		}
	}
	def := defaultWSParams()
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
	p.ChallengeROI = fix4(p.ChallengeROI, def.ChallengeROI)
	p.ChallengePt = fix2(p.ChallengePt, def.ChallengePt)
	p.PrepareROI = fix4(p.PrepareROI, def.PrepareROI)
	p.PreparePt = fix2(p.PreparePt, def.PreparePt)
	p.AutoPt = fix2(p.AutoPt, def.AutoPt)
	p.ContinuePt = fix2(p.ContinuePt, def.ContinuePt)
	p.MidPt = fix2(p.MidPt, def.MidPt)
	p.ListROI = fix4(p.ListROI, def.ListROI)
	p.ScrollFrom = fix2(p.ScrollFrom, def.ScrollFrom)
	p.ScrollTo = fix2(p.ScrollTo, def.ScrollTo)
	p.ShareROI = fix4(p.ShareROI, def.ShareROI)
	p.SharePt = fix2(p.SharePt, def.SharePt)
	p.WeChatROI = fix4(p.WeChatROI, def.WeChatROI)
	p.WeChatPt = fix2(p.WeChatPt, def.WeChatPt)
	p.BlankPt = fix2(p.BlankPt, def.BlankPt)
	if p.MaxFails <= 0 {
		p.MaxFails = def.MaxFails
	}
	if p.MaxRounds <= 0 {
		p.MaxRounds = def.MaxRounds
	}
	if p.DoShare == nil {
		p.DoShare = def.DoShare
	}
	if p.ShareWaitMS <= 0 {
		p.ShareWaitMS = def.ShareWaitMS
	}
	if p.ShareMaxTries <= 0 {
		p.ShareMaxTries = def.ShareMaxTries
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
	if p.ManualWaitMS <= 0 {
		p.ManualWaitMS = def.ManualWaitMS
	}
	if p.ManualJitterMS <= 0 {
		p.ManualJitterMS = def.ManualJitterMS
	}
	if p.ManualJitterMS > p.ManualWaitMS {
		p.ManualJitterMS = p.ManualWaitMS
	}
	return p, nil
}

// 周秘闻轮换表：2026-12-21（周一）这一周 = 镰鼬（百战），之后每周一顺延。
type wsRotationItem struct {
	Miwen string // 副本名（不确定的留空）
	Boss  string // 式神名（日志「未开启XXXX秘闻」用）
	Mode  string // 百战 / 竞速
}

var wsRotation = []wsRotationItem{
	{"夏之风物诗", "镰鼬", "百战"},
	{"妖刀之秘籍", "妖刀", "竞速"},
	{"河畔童谣", "河童", "竞速"},
	{"荒川之怒", "荒川", "百战"},
	{"伞剑的守护", "姑获鸟", "竞速"},
	{"山兔大暴走", "山兔", "竞速"},
	{"红叶的羁绊", "红叶", "竞速"},
	{"", "小鹿男", "竞速"},
	{"", "青行灯", "竞速"},
	{"雨女的等候", "雨女", "竞速"},
}

var wsRotationAnchor = time.Date(2026, 12, 21, 0, 0, 0, 0, time.Local)

// weeklySecretRotation 按日期推算当周周秘闻（每周一 00:00 换）。
func weeklySecretRotation(t time.Time) wsRotationItem {
	y, m, d := t.Date()
	local := time.Date(y, m, d, 0, 0, 0, 0, t.Location())
	days := int(local.Sub(wsRotationAnchor).Hours() / 24)
	// 向下取整到所在周（7 天一块；差一天以内不影响周一换周）。
	weeks := days / 7
	if days < 0 && days%7 != 0 {
		weeks--
	}
	n := len(wsRotation)
	idx := ((weeks % n) + n) % n
	return wsRotation[idx]
}

type wsScreen int

const (
	wsUnknown wsScreen = iota
	wsMain
	wsPrepare
	wsBattle
	wsResult
	wsFinal
	wsSharePanel
)

// classifyWS 按整屏 OCR 文本判断当前界面。
func classifyWS(text string) wsScreen {
	t := normalizeOCRText(text)
	if t == "" {
		return wsUnknown
	}
	has := func(kw string) bool { return strings.Contains(t, normalizeOCRText(kw)) }
	// 分享面板：有「最佳纪录」或「每周首次」
	if has("最佳纪录") || has("每周首次") {
		return wsSharePanel
	}
	// 第 10 层特殊结算页：通关阵容 / 通关式神种类（注意与主界面「通关式神 5种」区分）
	if has("通关阵容") || has("通关式神种类") {
		return wsFinal
	}
	// 胜利 / 失败结算 / 继续页
	if has("点击屏幕继续") || has("再次挑战") || has("本次通关时间") || has("夫败") || has("失败") {
		return wsResult
	}
	// 准备界面
	if has("准备") && (has("御魂") || has("加成") || has("点击式神区域") || has("点击式神")) {
		return wsPrepare
	}
	// 战斗界面
	if has("手动") || has("自动") || has("回合") || has("特殊机制") {
		return wsBattle
	}
	// 周秘闻主界面（层列表）
	if has("挑战") || has("排行") || has("通关录像") || has("尚未通关") || has("通关式神") || has("已获得") || has("未通关") {
		return wsMain
	}
	return wsUnknown
}

// wsIsFailText 失败页特征（OCR 会把「失败」认成「夫败」）。
func wsIsFailText(text string) bool {
	t := normalizeOCRText(text)
	return strings.Contains(t, "再次挑战") || strings.Contains(t, "夫败") ||
		strings.Contains(t, "失败") || strings.Contains(t, "提升自己") ||
		strings.Contains(t, "提升式神") || strings.Contains(t, "提升阴阳师") ||
		strings.Contains(t, "提升战斗力") || strings.Contains(t, "提升")
}

// wsAllClear 主界面文本是否表示全部层都打完了（没有未通关 / 尚未通关）。
func wsAllClear(text string) bool {
	t := normalizeOCRText(text)
	if strings.Contains(t, "尚未通关") || strings.Contains(t, "未通关") {
		return false
	}
	return strings.Contains(t, "通关式神") || strings.Contains(t, "已获得")
}

// wsManualWaitMS 在 wait ± jitter 之间随机取一个等待毫秒数（防检测脚本的固定节奏）。
func wsManualWaitMS(waitMS, jitterMS int) int {
	if waitMS <= 0 {
		waitMS = 15000
	}
	if jitterMS <= 0 {
		return waitMS
	}
	if jitterMS > waitMS {
		jitterMS = waitMS
	}
	return waitMS - jitterMS + rand.Intn(2*jitterMS+1)
}

func wsGrab(ctx *maa.Context, p wsParams) (*cdbFrame, error) {
	scene, err := grabActScene(ctx, p.Ref)
	if err != nil {
		return nil, err
	}
	full := []int{0, 0, p.Ref[0], p.Ref[1]}
	lines, _ := ocrScene(ctx, scene, full, 0.3)
	return &cdbFrame{scene: scene, lines: lines, text: joinOCRText(lines)}, nil
}

func wsSwipe(ctx *maa.Context, f *cdbFrame, from, to []int) {
	x1, y1 := cdbPoint(f.scene, from)
	x2, y2 := cdbPoint(f.scene, to)
	swipe(ctx, x1, y1, x2, y2, 500*time.Millisecond)
}

// wsHasFirstInList 层列表区里是否出现「首次」（第 10 层皮肤未获取标签）。
func wsHasFirstInList(ctx *maa.Context, f *cdbFrame, p wsParams) bool {
	lines, ok := ocrScene(ctx, f.scene, p.ListROI, 0.3)
	if !ok {
		return false
	}
	for _, it := range lines {
		if strings.Contains(normalizeOCRText(it.Text), "首次") {
			return true
		}
	}
	return false
}

// wsCheckOpened 把层列表滚到底，检查是否有「首次」。
// 返回 true = 已开启（可挑战），false = 未开启（第 10 层皮肤未获取）。
func wsCheckOpened(ctx *maa.Context, p wsParams) (*cdbFrame, bool) {
	f, err := wsGrab(ctx, p)
	if err != nil {
		logf("%s: 截图失败: %v", wsName, err)
		return nil, true
	}
	if wsHasFirstInList(ctx, f, p) {
		return f, false
	}
	last := normalizeOCRText(f.text)
	for i := 0; i < 6; i++ {
		wsSwipe(ctx, f, p.ScrollFrom, p.ScrollTo)
		sleepMS(900)
		nf, err := wsGrab(ctx, p)
		if err != nil {
			continue
		}
		f = nf
		if wsHasFirstInList(ctx, f, p) {
			return f, false
		}
		cur := normalizeOCRText(f.text)
		if cur == last {
			break // 滚不动了 = 到底
		}
		last = cur
	}
	return f, true
}

// wsEnsureMain 确保当前在周秘闻主界面。若在分享面板则点空白退出后再看。
func wsEnsureMain(ctx *maa.Context, p wsParams) (*cdbFrame, bool) {
	for i := 0; i < 3; i++ {
		f, err := wsGrab(ctx, p)
		if err != nil {
			sleepMS(1000)
			continue
		}
		sc := classifyWS(f.text)
		if sc == wsMain {
			return f, true
		}
		if sc == wsSharePanel {
			cdbTapPt(ctx, f, p.BlankPt)
			sleepMS(1200)
			continue
		}
		return f, false
	}
	return nil, false
}

// wsShare 周秘闻每周首次分享（勾玉 ×20）。
func wsShare(ctx *maa.Context, p wsParams) {
	f, err := wsGrab(ctx, p)
	if err != nil {
		logf("%s: 分享前截图失败: %v", wsName, err)
		return
	}
	if classifyWS(f.text) != wsMain {
		nf, ok := wsEnsureMain(ctx, p)
		if !ok {
			logf("%s: 不在周秘闻主界面，跳过分享", wsName)
			return
		}
		f = nf
	}
	// 1) 点主界面底部「分享」
	if cdbTapTextOrPoint(ctx, f, p.ShareROI, "分享", p.SharePt) {
		logf("%s: 点主界面「分享」按钮", wsName)
	} else {
		logf("%s: 点分享按钮失败", wsName)
		return
	}
	sleepMS(p.ShareWaitMS)
	f, err = wsGrab(ctx, p)
	if err != nil {
		logf("%s: 分享面板截图失败: %v", wsName, err)
		return
	}
	if classifyWS(f.text) != wsSharePanel {
		logf("%s: 点分享后未进入分享面板 OCR=%s", wsName, clipText(f.text, 100))
		return
	}
	if !strings.Contains(normalizeOCRText(f.text), "每周首次") {
		logf("%s: 本周没有「每周首次」分享奖励，关闭分享面板", wsName)
		cdbTapPt(ctx, f, p.BlankPt)
		sleepMS(1000)
		return
	}
	logf("%s: 分享面板有「每周首次」奖励", wsName)

	// 2) 点「微信」
	if lines, ok := ocrScene(ctx, f.scene, p.WeChatROI, 0.3); ok {
		if it, found := pickOCRLine(lines, "微信"); found {
			x, y := ocrLineCenter(it)
			logf("%s: 点「微信」(%d,%d)", wsName, x, y)
			tap(ctx, x, y)
		} else {
			cdbTapPt(ctx, f, p.WeChatPt)
			logf("%s: 未识别到「微信」文字，点回退点", wsName)
		}
	} else {
		cdbTapPt(ctx, f, p.WeChatPt)
		logf("%s: 微信按钮区 OCR 失败，点回退点", wsName)
	}
	sleepMS(p.ShareWaitMS)

	// 3) 在空白处点击，直到弹出奖励（实测 2026-12-22：点微信会先弹二维码提示「打开阴阳师…点击扫一扫」，
	//    空白点必须在弹窗外（ref 1125,169）才能关掉；再点一次关分享面板）。
	for i := 0; i < p.ShareMaxTries; i++ {
		nf, err := wsGrab(ctx, p)
		if err == nil {
			t := normalizeOCRText(nf.text)
			if strings.Contains(t, "获得") || strings.Contains(t, "奖励") ||
				strings.Contains(t, "分享成功") || strings.Contains(t, "已分享") {
				logf("%s: 已弹出分享奖励 OCR=%s", wsName, clipText(nf.text, 120))
				return
			}
			if classifyWS(nf.text) == wsMain && !strings.Contains(t, "扫码") {
				logf("%s: 已回到周秘闻主界面，分享结束", wsName)
				return
			}
			cdbTapPt(ctx, nf, p.BlankPt)
		}
		sleepMS(1200)
	}
	logf("%s: 点完 %d 次空白仍未识别到奖励浮层", wsName, p.ShareMaxTries)
}

// runWeeklySecret 是 actWeeklySecret 的真实实现。
func runWeeklySecret(ctx *maa.Context, arg *maa.CustomActionArg) bool {
	p, err := parseWSParams(arg.CustomActionParam)
	if err != nil {
		logf("%s: 参数解析失败: %v", wsName, err)
		return false
	}
	rot := weeklySecretRotation(time.Now())
	name := p.MiwenName
	if name == "" {
		name = rot.Boss
	}
	logf("%s: 开始周秘闻（本周轮换：%s / %s，模式 %s）", wsName, rot.Boss, rot.Miwen, rot.Mode)
	if p.DryRun {
		logf("%s: dry_run 不实际点击", wsName)
		return true
	}

	// 1) 确认已在周秘闻界面
	f, ok := wsEnsureMain(ctx, p)
	if !ok {
		logf("%s: 当前不在周秘闻界面，退出", wsName)
		return false
	}

	// 2) 开启判定：第 10 层皮肤「首次」= 未开启 → 跳过
	f, opened := wsCheckOpened(ctx, p)
	if !opened {
		logf("%s: 未开启%s秘闻（第 10 层皮肤未获取），跳过", wsName, name)
		return true
	}
	_ = f

	// 3) 挑战循环
	fails := 0
	done := false
	manualStreak := 0 // 连续读到「手动」的次数（防 OCR 把自动误读成手动）
	autoDone := false // 本场战斗是否已处理过自动（等一次 + 点一次）
	for round := 0; round < p.MaxRounds && !done; round++ {
		f, err := wsGrab(ctx, p)
		if err != nil {
			sleepMS(p.PollMS)
			continue
		}
		sc := classifyWS(f.text)
		if sc != wsBattle {
			manualStreak = 0
			autoDone = false
		}
		switch sc {
		case wsMain:
			if wsAllClear(f.text) {
				logf("%s: 全部层数已通关，结束挑战循环", wsName)
				done = true
				break
			}
			if fails >= p.MaxFails {
				logf("%s: 连续 %d 次失败，停止挑战", wsName, fails)
				done = true
				break
			}
			logf("%s: 主界面，点「挑战」", wsName)
			if !cdbTapTextOrPoint(ctx, f, p.ChallengeROI, "挑战", p.ChallengePt) {
				logf("%s: 点挑战失败", wsName)
				done = true
				break
			}
			sleepMS(p.StepWaitMS)

		case wsPrepare:
			logf("%s: 准备界面，点「准备」", wsName)
			if !cdbTapTextOrPoint(ctx, f, p.PrepareROI, "准备", p.PreparePt) {
				logf("%s: 点准备失败", wsName)
				done = true
				break
			}
			sleepMS(p.StepWaitMS)

		case wsBattle:
			nrm := normalizeOCRText(f.text)
			if strings.Contains(nrm, "自动") {
				autoDone = true
				manualStreak = 0
				sleepMS(p.PollMS)
				continue
			}
			if strings.Contains(nrm, "手动") {
				manualStreak++
				// 连续 2 帧都是「手动」才算手动（防 OCR 误读）；每场战斗只等一次、点一次
				if !autoDone && manualStreak >= 2 {
					wait := wsManualWaitMS(p.ManualWaitMS, p.ManualJitterMS)
					logf("%s: 战斗为手动，等 %.1fs 让玩家调整技能施法，然后切自动", wsName, float64(wait)/1000)
					sleepMS(wait)
					nf, err := wsGrab(ctx, p)
					if err == nil && strings.Contains(normalizeOCRText(nf.text), "手动") {
						cdbTapPt(ctx, nf, p.AutoPt)
						autoDone = true
						logf("%s: 已点自动", wsName)
						sleepMS(1200)
					}
					manualStreak = 0
					continue
				}
				sleepMS(p.PollMS)
				continue
			}
			sleepMS(p.PollMS)

		case wsResult:
			isFail := wsIsFailText(f.text)
			if it, found := pickOCRLine(f.lines, "点击屏幕继续"); found {
				x, y := ocrLineCenter(it)
				logf("%s: 结算页点「点击屏幕继续」(%d,%d)", wsName, x, y)
				tap(ctx, x, y)
			} else {
				logf("%s: 结算页点「点击屏幕继续」（回退点）", wsName)
				cdbTapPt(ctx, f, p.ContinuePt)
			}
			if isFail {
				fails++
				logf("%s: 挑战失败（连续 %d/%d）OCR=%s", wsName, fails, p.MaxFails, clipText(f.text, 90))
				if fails >= p.MaxFails {
					logf("%s: 连续 %d 次失败，停止挑战", wsName, fails)
					done = true
				}
			} else {
				fails = 0
				logf("%s: 本层胜利", wsName)
			}
			sleepMS(p.StepWaitMS)

		case wsFinal:
			logf("%s: 第 10 层特殊结算页，点画面中间退出（不点分享）", wsName)
			cdbTapPt(ctx, f, p.MidPt)
			fails = 0
			sleepMS(p.StepWaitMS)

		case wsSharePanel:
			logf("%s: 意外进入分享面板，点空白关闭", wsName)
			cdbTapPt(ctx, f, p.BlankPt)
			sleepMS(1200)

		default:
			sleepMS(p.PollMS)
		}
	}

	// 4) 每周首次分享（勾玉 ×20）
	if p.DoShare != nil && *p.DoShare {
		wsShare(ctx, p)
	}
	logf("%s: 周秘闻流程结束", wsName)
	return true
}
