# desktop-helper 客户端说明（给 Muse 看）v0.4.0

笔记本上跑着一个小帮手程序，经 Tailscale 私人网络接收指令，执行截图、鼠标、键盘操作。

**没有钥匙。** 小帮手按连接的来源 Tailscale 设备地址认人：你的设备地址必须先被用户登记进笔记本的名单（setup.ps1），否则统一回 `unauthorized`。被拒时不要反复重试，告诉用户，并报出你自己的 tailnet 地址（`tailscale ip` / status 里你那台设备的地址），让用户核对名单里登记的是不是这个地址；你重新入网后地址可能变，需要用户用新地址重新登记。

## 连接方式

- 地址：笔记本的 Tailscale IPv4 地址（形如 `100.x.y.z`，由用户告诉你），端口默认 `47821`。
- 协议：TCP，一次连接发一行 JSON，收一行 JSON 回复，然后断开。
- 从 Muse 的虚拟机连过去，要走运行时代理的 Tailscale 出口（普通网络到不了私人网络）：

```bash
tunnel_proxy="${HTTPS_PROXY%:*}:3130"
```

然后用 HTTP CONNECT 经这个代理连到笔记本地址和端口。现成的示例客户端 `client-example.py` 已经处理好了这一步：

```bash
python3 client-example.py --host <TAILSCALE_IP> --proxy "$tunnel_proxy" ping
```

## 请求格式

```json
{"action": "ping", "params": {}}
```

不要带 token。旧版的 `client` 字段如果带了，必须和名单里你这个地址对应的名字一致，否则被拒；最省事是不带。

回复成功：`{"ok": true, "action": "ping", "result": {...}}`
回复失败：`{"ok": false, "error": "..."}`（地址不在名单、已被停用等统一回 `unauthorized`）

## 动作一览

| action | params | 说明 |
|---|---|---|
| `ping` | 无 | 回复含版本、笔记本时间、整块画面范围 `screen`、每台显示器 `monitors`（编号、设备名、是否主显示器、位置大小） |
| `screenshot` | `max_width`（可选，100–10000）、`monitor`（可选，显示器编号） | 默认截所有显示器拼图；带 `monitor` 只截那一台。回复含 `screen`（本次截图范围）、`virtual_screen`（整块范围）、`monitors`、图片宽高、`data_base64`（PNG） |
| `mouse_move` | `x`, `y` | 坐标是整块画面（所有显示器拼接）的像素坐标，原点见 ping/截图回复的 `screen.x/y`，可以是负数 |
| `mouse_click` | `button`（left/right/middle，默认 left）、`double`（可选）、`x`,`y`（可选，先移动再点） | |
| `type_text` | `text`（最多 10000 字） | 中英文都可以；80 字以内逐字打，80 字以上剪贴板粘贴并保存/恢复原剪贴板 |
| `hotkey` | `keys`：`"ctrl+c"` 或 `["ctrl","c"]`，最多 6 个键 | 支持 ctrl/alt/shift/win、字母数字、F1–F12、方向键、enter/esc/tab/space 等；标点键位按美式布局 |
| `mouse_drag` | `x1`,`y1`,`x2`,`y2`、`button`（默认 left）、`duration_ms`（默认 500，上限 5000） | 按住拖动，分步移动 |
| `mouse_scroll` | `notches`（正数向上、负数向下，±100 以内）、`horizontal`（可选，左右滚）、`x`,`y`（可选，先移动） | |
| `mouse_down` / `mouse_up` | `button`（默认 left），down 可带 `x`,`y` | 按住不放；30 秒自动松开，紧急暂停立刻松开 |
| `key_down` / `key_up` | `key`，如 `ctrl`、`shift` | 按住不放；30 秒自动松开，紧急暂停立刻松开 |
| `list_clients` | 无 | 返回已授权设备名单（名字、设备地址、是否启用） |
| `list_windows` | 无 | 回复可见窗口的标题和进程号，最多 100 个 |

## 多台显示器与坐标

- 坐标是整块拼接画面的像素坐标。主显示器左上角通常是 (0,0)，它左边/上边的显示器坐标为负数。先 ping 拿 `monitors`，弄清每台显示器在哪，再决定点哪。
- 截图缩小过（`max_width`）时，图上坐标换算成点击坐标：`点击x = screen.x + 图上x * screen.width / image_width`，y 同理。用本次截图回复的 `screen`（只截一台时是那台的范围），不要用 `virtual_screen` 去换算单台截图。
- 各显示器缩放比例不同时，小帮手按每台的真实像素工作，截图与坐标一致；你只管按上面的公式换算。

没有运行命令、读写文件的动作，不要试图绕过。

## 操作规矩

- 删除、发送、付款、提交这类不可逆或对外的动作，先向用户复述要做什么、等用户确认，再点下去。
- 锁屏、登录界面、管理员确认弹窗操控不了；遇到就停下告诉用户，不要反复重试。
- 一次只处理一个请求；多个 Muse 同时操作会排队。操作前先截图确认当前画面，不要凭记忆点坐标。
- 每次操作都会记在笔记本的日志里（时间、客户端名、来源地址、动作类型），这是设计好的，不要试图规避。

笔记本前的人按 Ctrl+Alt+Q 可紧急暂停全部远程操控，再按一次恢复；暂停期间所有动作都会被拒绝并返回 paused 错误。遇到这个错误不要重试，等人恢复后再继续。


## 元素读取（v0.4.0 新增，UI Automation）

先读元素、再截图确认，是推荐的混合用法：元素给精确坐标和状态，截图给视觉兜底。`bounding_rect` 与 `center` 是与截图/点击一致的屏幕物理像素。目标窗口默认前台窗口，也可传 `window_title`（标题子串）或 `hwnd`。白名单、暂停、日志规则与其它动作一致；密码框的 `value` 一律为 null。

| action | params | 说明 |
|---|---|---|
| `ui_snapshot` | `window_title`/`hwnd`（可选）、`max_depth`（默认 12）、`max_nodes`（默认 300） | 返回修剪后的元素树：每元素含 `id`（本次快照编号）、`name`、`control_type`、`automation_id`、`class_name`、`bounding_rect`、`center`、`is_enabled`、`is_offscreen`、`patterns`、输入框 `value`（截断）；结果含 `window`（标题/进程/矩形）、`node_count`、`truncated` |
| `ui_find` | `name`（子串，`exact:true` 为精确）、`control_type`、`automation_id` 至少一个；可加窗口定位参数 | 返回匹配元素列表（含 rect 与中心点），最多 50 个 |
| `ui_invoke` | `id`（最近一次快照）或 `name`+`control_type`（可加 `exact`、窗口定位） | 依次试 Invoke/Toggle/SelectionItem/ExpandCollapse，报告实际 `pattern`；不存在/禁用/无 pattern 明确报错，不会改走坐标点击 |
| `ui_set_value` | 同上定位 + `text` | ValuePattern 填值并读回校验，报告 `value_readback` 与 `matches`；不支持则报错。日志只记长度 |
| `ui_focus` | 同上定位 | 把键盘焦点移到元素 |

自绘界面（微信聊天区、MuMu、游戏画布等）元素树可能稀疏：`node_count` 小、具名元素少时不要假装读到了，改走截图定位。元素 `id` 只对最近一次 `ui_snapshot` 有效，界面变化后重新快照。

## 后台优先投递（v0.4.0 新增）

目标：不抢用户物理鼠标键盘、不抢前台焦点。统一动作 `act`（kind=click/drag/scroll/type/key/move），
或给现有动作（mouse_click/type_text/hotkey/mouse_scroll/mouse_drag/mouse_move/mouse_down/up/key_down/up/ui_focus）
加 `delivery` 参数：

- `delivery:"background"`：只走不抢通道，做不到返回结构化错误
  `{"ok":false,"error_code":"background_unavailable","error":"原因…"}`，绝不自动降级前台。
- `delivery:"foreground"`：显式租约，允许 SendInput 抢占，红框亮起，日志记录 lease_start/lease_end。
  用户近 1.5 秒内有物理键鼠活动时拒绝并返回 `error_code:"user_active"`；
  传 `wait_ms`（0–30000）可等待用户停手后执行。
- `act` 不带 delivery 时默认 background（设置「后台优先」开时）；旧动作不带 delivery 保持原前台行为（兼容），
  但同样受用户活动守卫保护。`ui_focus` 例外：默认拒绝，须 `delivery:"foreground"` 或 `allow_focus:true`。

每个动作结果带 `delivery_mode`：`uia` / `postmessage` / `synthetic_pointer` / `sendinput`，
日志行尾 `via=<channel>`。`verified:false` 表示投递了但无法确认生效，不要当成功证据。

通道顺序（background click）：UIA hit-test Invoke → PostMessage 子控件 → 合成笔注入。
- UIA：标准控件最稳，不动光标；自绘界面（微信/游戏/Canvas）元素树稀疏则走不通。
- PostMessage：传统 Win32 后台/遮挡窗口可达；Chromium/Electron DOM、UWP、GTK、终端、微信/QQ 等
  已知丢弃清单直接报错。投递的按键不更新修饰键状态，依赖 GetKeyState 的组合键可能不触发。
- 合成笔：可见坐标点击/拖拽/滑动，光标保存并恢复；目标被遮挡时报错，绝不误点遮挡窗口。
  合成指针可能激活目标窗口（系统行为），需要绝对不激活时只用 UIA/PostMessage。
- type/key 的 background 必须带明确目标（`window_title`/`hwnd`，或元素 `name`/`automation_id` 走 UIA 填值）。

仍需前台租约的场景：mouse_move、按住不放（mouse_down/key_down）、无目标打字、
被遮挡的 Chromium/自绘/游戏窗口、右键/中键落在丢弃清单应用上、UAC/管理员窗口。

ping 新增字段：background_first/user_guard/user_guard_ms/user_idle_ms/cursor/foreground_title/delivery_modes。
新增动作 `ui_scroll`（ScrollPattern）。设置页可开关后台优先与用户活动守卫。
