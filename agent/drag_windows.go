//go:build windows

package main

// 为什么要在 agent 里自己发消息：卡片条只能靠「鼠标按下 → 逐步移动 → 抬起」滚动，
// Maa 的 PostSwipe（2 个点）和 PostTouchDown/Move/Up 这套在这款游戏（Unity）上都不动，
// 实测只有像 python 那样一次发 20 多步 WM_MOUSEMOVE 才滚得动。
//
// 目标窗口按标题找（默认「阴阳师」），坐标是**客户区**坐标，跟 Maa 的截图坐标不是一个空间，
// 所以调用方要按客户区尺寸换算。

import (
	"syscall"
	"time"
	"unsafe"
)

var (
	user32                     = syscall.NewLazyDLL("user32.dll")
	procEnumWindows            = user32.NewProc("EnumWindows")
	procIsWindowVisible        = user32.NewProc("IsWindowVisible")
	procGetWindowTextLengthW   = user32.NewProc("GetWindowTextLengthW")
	procGetWindowTextW         = user32.NewProc("GetWindowTextW")
	procGetClientRect          = user32.NewProc("GetClientRect")
	procPostMessageW           = user32.NewProc("PostMessageW")
	procIsIconic               = user32.NewProc("IsIconic")
	procShowWindow             = user32.NewProc("ShowWindow")
	procGetForegroundWindow    = user32.NewProc("GetForegroundWindow")
)

// ensureWindow 保证窗口没被最小化。
//
// 阴阳师客户端失去前台一段时间后会自己最小化，最小化时 Maa 的 PrintWindow 只能拿到全黑图，
// 后续所有识别都会「什么都没匹配到」——表现很像识别坏了，其实是窗口没显示。
func ensureWindow(hwnd uintptr) bool {
	if hwnd == 0 {
		return false
	}
	for i := 0; i < 3; i++ {
		iconic, _, _ := procIsIconic.Call(hwnd)
		if iconic == 0 {
			if w, h := clientSize(hwnd); w > 0 && h > 0 {
				return true
			}
		}
		procShowWindow.Call(hwnd, 9) // SW_RESTORE
		time.Sleep(500 * time.Millisecond)
	}
	w, h := clientSize(hwnd)
	return w > 0 && h > 0
}

const (
	wmMouseMove   = 0x0200
	wmLButtonDown = 0x0201
	wmLButtonUp   = 0x0202
)

// findGameWindow 找标题里含 keyword 的可见窗口（取第一个）。
func findGameWindow(keyword string) uintptr {
	var found uintptr
	cb := syscall.NewCallback(func(hwnd uintptr, _ uintptr) uintptr {
		if ok, _, _ := procIsWindowVisible.Call(hwnd); ok == 0 {
			return 1 // 继续枚举
		}
		n, _, _ := procGetWindowTextLengthW.Call(hwnd)
		if n == 0 {
			return 1
		}
		buf := make([]uint16, n+1)
		procGetWindowTextW.Call(hwnd, uintptr(unsafe.Pointer(&buf[0])), n+1)
		if containsFold(syscall.UTF16ToString(buf), keyword) {
			found = hwnd
			return 0 // 停止枚举
		}
		return 1
	})
	procEnumWindows.Call(cb, 0)
	return found
}

// clientSize 取窗口客户区尺寸。
func clientSize(hwnd uintptr) (int, int) {
	type rect struct{ left, top, right, bottom int32 }
	var r rect
	procGetClientRect.Call(hwnd, uintptr(unsafe.Pointer(&r)))
	return int(r.right - r.left), int(r.bottom - r.top)
}

func postMouse(hwnd uintptr, msg uintptr, wparam uintptr, x, y int) {
	lp := uintptr((y&0xFFFF)<<16 | (x & 0xFFFF))
	procPostMessageW.Call(hwnd, msg, wparam, lp)
}

// dragClient 在客户区做一次拖动（按下 → steps 段移动 → 抬起），每段停 stepMs。
// 返回 false 表示窗口不可用或客户区尺寸取不到。
func dragClient(hwnd uintptr, x1, y1, x2, y2 int, steps int, stepMs int) bool {
	return dragClientPath(hwnd, [][2]int{{x1, y1}, {x2, y2}}, steps, stepMs)
}

// dragClientPath 沿折线分段拖动：按下 → 依次走完每个拐点（每段 steps 步）→ 抬起。
//
// 为什么需要折线（2026-12-04）：把卡拖到**最左边第 1 个出战位**时，直线路径
// 会从卡片条斜穿「搜索式神」输入框、且位移只有 ~70px，游戏容易当成点击/按住不动，
// 结果第 1 位始终替换不进去（第 2~5 位距离远反而正常）。
// 折线走「先垂直拖出卡片条 → 再水平落到出战位」，两段都是明确的拖拽手势。
func dragClientPath(hwnd uintptr, pts [][2]int, steps int, stepMs int) bool {
	return dragClientPathPause(hwnd, pts, steps, stepMs, 0)
}

// dragClientPathPause 与 dragClientPath 相同，但在每个拐点额外停 pauseMs 毫秒。
//
// 为什么要停：拖到出战位这种「悬停即放置」的目标，游戏要一小段时间才确认落点；
// 拐点直接冲过去时，实测落点会偏 10px 以上（第 1/2 位替换不稳的主因之一）。
func dragClientPathPause(hwnd uintptr, pts [][2]int, steps int, stepMs int, pauseMs int) bool {
	if hwnd == 0 || len(pts) < 2 {
		return false
	}
	if w, h := clientSize(hwnd); w <= 0 || h <= 0 {
		return false
	}
	if steps < 2 {
		steps = 2
	}
	x1, y1 := pts[0][0], pts[0][1]
	postMouse(hwnd, wmMouseMove, 0, x1, y1)
	time.Sleep(40 * time.Millisecond)
	postMouse(hwnd, wmLButtonDown, 1, x1, y1)
	time.Sleep(60 * time.Millisecond)
	for seg := 1; seg < len(pts); seg++ {
		ax, ay := pts[seg-1][0], pts[seg-1][1]
		bx, by := pts[seg][0], pts[seg][1]
		for i := 1; i <= steps; i++ {
			postMouse(hwnd, wmMouseMove, 1, ax+(bx-ax)*i/steps, ay+(by-ay)*i/steps)
			time.Sleep(time.Duration(stepMs) * time.Millisecond)
		}
		if pauseMs > 0 && seg < len(pts)-1 {
			time.Sleep(time.Duration(pauseMs) * time.Millisecond)
		}
	}
	// 落点停久一点：短距离拖拽时游戏要时间确认「这是放到第 N 位」
	time.Sleep(80 * time.Millisecond)
	last := pts[len(pts)-1]
	postMouse(hwnd, wmLButtonUp, 0, last[0], last[1])
	return true
}
