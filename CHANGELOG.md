# 更新日志

这里记录 SSMP fork 每次发布中对玩家有影响的改动。

## [Unreleased]

## [0.5.40] - 2026-12-08

### 联机与战斗同步

- 修复队友移动时偶尔被拉回旧位置的问题。服务器会忽略迟到的位置，同时处理同一包中的其他有效更新。 [#89](https://github.com/JadeWithinInk/SSMP/pull/89)
- 三人及以上同房时，一次命中或敌人状态变化只需向房主上传一份，再由房主转发给相应队友。 [#90](https://github.com/JadeWithinInk/SSMP/pull/90)
- Steam 中继收到消息后，会将收包间隔从 17 毫秒缩短到 6 毫秒，通道空闲后恢复原间隔。 [#88](https://github.com/JadeWithinInk/SSMP/pull/88)
- Steam 自动 UDP 直连可用时，能独立发送的最新位置会优先发出。战斗事件按顺序处理，存档分块也会持续发送。 [#92](https://github.com/JadeWithinInk/SSMP/pull/92)

## [0.5.39] - 2026-12-08

### 联机存档与回档

- 联机时，房主按 F5 会保存当前槽位和全队位置。下次原班队员选回各自的槽位即可从这里继续，之后在长椅或其他存档点保存会更新继续位置。 [#86](https://github.com/JadeWithinInk/SSMP/pull/86)
- 暂停菜单「联机存档」、长按 F9 和钢魂回档都读取当前联机档。 [#86](https://github.com/JadeWithinInk/SSMP/pull/86)

### 战斗同步

- 拼刀和弹反默认只让出手者本机停顿，顿帧减半，结束后自动追帧。可在房间设置中关闭。 [#80](https://github.com/JadeWithinInk/SSMP/pull/80)
- 修复怪物已退场后，迟到的命中可能误伤同名怪物的问题。 [#81](https://github.com/JadeWithinInk/SSMP/pull/81)
- 修复三人联机换房后，仍在场的玩家可能被认成已离场队友的问题。 [#82](https://github.com/JadeWithinInk/SSMP/pull/82)

### 界面与联机

- Steam 联机菜单新增「自动 UDP 直连」开关，默认开启。关闭后，下次开房或加入时使用 Steam 中继。 [#83](https://github.com/JadeWithinInk/SSMP/pull/83)
- 速通计时使用原版念珠数字，移除背景底板。 [#85](https://github.com/JadeWithinInk/SSMP/pull/85)
- README 新增联机功能总览和常用命令。 [#84](https://github.com/JadeWithinInk/SSMP/pull/84)

### 下载与兼容性

- 正式安装包、版本标签和更新说明会同步到 Gitee。 [#87](https://github.com/JadeWithinInk/SSMP/pull/87)
- 联机握手已更新，房主和客机需要一起升级到 0.5.39。 [#86](https://github.com/JadeWithinInk/SSMP/pull/86)

## [0.5.38] - 2026-12-07

### 战斗同步

- 加入临时诊断日志（前缀 `[Diag]`），记录顿帧、拼刀、命中耗时、Boss 等待主机与位置校正和慢帧，用于定位失心蕾丝战中拼刀卡顿和客机冲刺攻击掉帧。定位后会移除。 [#79](https://github.com/JadeWithinInk/SSMP/pull/79)

### 存档与回档

- 快速回档后不再持续黑屏，等画面淡入后才恢复全队。 [#71](https://github.com/JadeWithinInk/SSMP/pull/71)
- 快速回档后本地角色恢复显示。 [#74](https://github.com/JadeWithinInk/SSMP/pull/74)
- F5 全队快速存档允许在地面跑动时使用。钢魂死亡结算只显示一个「全队回档」按钮，自动选最新有效档，最新档无效时退到上一份。 [#75](https://github.com/JadeWithinInk/SSMP/pull/75)

### 界面与联机

- 返回标题后再次点击「开始联机」不再无响应。 [#72](https://github.com/JadeWithinInk/SSMP/pull/72)
- 速通计时 HUD 的时间数字不再被截断。 [#73](https://github.com/JadeWithinInk/SSMP/pull/73)
- 接受 Steam 邀请或从好友列表加入后，自动打开联机界面进入候场，从邀请冷启动游戏也能直接加入。 [#77](https://github.com/JadeWithinInk/SSMP/pull/77)

### 日志

- 每次启动的日志单独保存到 `BepInEx\SSMP-logs\`，保留最近 10 天，重启游戏不再覆盖。导出诊断文件时附带本次日志。 [#78](https://github.com/JadeWithinInk/SSMP/pull/78)

### 兼容性

- 联机玩家需要一起升级到 0.5.38。

## [0.5.37] - 2026-12-07

### 战斗同步

- 主客机的怪物从同一招式走入不同分支后，客机跳过已经走过的旧步骤，避免倒回旧动作并留下攻击判定。 [#69](https://github.com/JadeWithinInk/SSMP/pull/69)
- 怪物在同一帧反复搜索落点时，合并循环中的日志和状态更新，减少场景主机的同步开销。怪物进入等待或离开循环时，客机会及时收到该步骤。 [#70](https://github.com/JadeWithinInk/SSMP/pull/70)

### 兼容性

- 联机玩家需要一起升级到 0.5.37。

## [0.5.36] - 2026-12-06

### 战斗同步

- 怪物起手对齐位置前会检查目标姿态。如果对齐后会碰到本机玩家，怪物会从原处出招，避免校准位置造成额外受伤。 [#60](https://github.com/JadeWithinInk/SSMP/pull/60)
- 联机时恢复受击者本机的一半受击停顿。女巫纹章敷丝命中也使用一半的本机停顿。 [#63](https://github.com/JadeWithinInk/SSMP/pull/63)
- 怪物按时间保留近期动作，减少迟到的同步消息把怪物拉回旧动作。强制切换状态后会清除该状态机的旧历史。 [#61](https://github.com/JadeWithinInk/SSMP/pull/61)
- 怪物抓住玩家期间，等待本体及附属部位上的抓取结束再应用远端动作，避免队友侧的状态更新打断抓取。 [#64](https://github.com/JadeWithinInk/SSMP/pull/64)
- 按同一发送者产生消息的顺序处理命中和联机存档事件，避免死亡消息先于前几次命中结算。 [#68](https://github.com/JadeWithinInk/SSMP/pull/68)

### 场景与机关

- 修复队友用过钉刺后离房时，已销毁的钉刺可能中断离房清理并留下玩家残影的问题。 [#59](https://github.com/JadeWithinInk/SSMP/pull/59)
- 竞技场已经关门、场景主机离房时，等待玩家会向接任者重发开战请求。超时仍会打开门。 [#62](https://github.com/JadeWithinInk/SSMP/pull/62)
- 玩家离房、退出存档或掉线时，释放该玩家占用的踏板、拉环、轨道齿轮、舱门和付费长椅。其他玩家的占用继续生效。 [#66](https://github.com/JadeWithinInk/SSMP/pull/66)

### 皮肤与内存

- 使用皮肤或关闭斗篷换色时，Player Color 首次进场只登记蒙版路径。实际使用换色时按需载入。 [#65](https://github.com/JadeWithinInk/SSMP/pull/65)
- 跨房间复用仍匹配当前皮肤文件的 Customizer 贴图，减少反复换房时的重复加载。 [#67](https://github.com/JadeWithinInk/SSMP/pull/67)

### 兼容性

- 联机消息格式已更新，房主和客机需要一起升级到 0.5.36。

## [0.5.35] - 2026-12-05

### 联机菜单

- 联机主菜单、Steam、直连、双人候场和设置页面改用《丝之歌》原生菜单控件，并调整手柄焦点和返回操作。 [#58](https://github.com/JadeWithinInk/SSMP/pull/58)

### 速通计时

- 可在「选项 → 个人设置」开启速通计时，选择 5 小时、24 小时或自定义目标。普通和钢魂存档在单人或联机时都能显示已用时间，以及距目标的剩余或超时时间。计时默认关闭。 [#57](https://github.com/JadeWithinInk/SSMP/pull/57)

### 修复

- 进入队友所在房间时，怪物显示前先应用已同步的位置和朝向，减少刚进房时看到怪物跳位。 [#56](https://github.com/JadeWithinInk/SSMP/pull/56)

### 兼容性

- 房主和客机需要一起升级到 0.5.35。

## [0.5.34] - 2026-12-05

### 钢魂联机

- 受到致命伤时进入救援茧，存活的队友攻击 5 次可救起。确认全队阵亡才进入永久死亡结算。开启回档询问时，房主在此时决定是否恢复全队快速档。掉线不计作阵亡。 [#55](https://github.com/JadeWithinInk/SSMP/pull/55)
- 回档界面采用深色底幕、原生装饰和选择光标。存档位置单独显示，碎档仍需二次确认，确认页默认选中「返回」。

### 联机暂停

- 房主或客机打开暂停菜单、背包或背包地图都会暂停房间。最后一个菜单关闭后恢复。玩家断线时清理该玩家的暂停状态。

### 兼容性

- 房主和客机需要一起升级到 0.5.34。

## [0.5.33] - 2026-12-05

### 兼容性

- 玩家位置的联机数据格式已更新，房主和客机需要一起升级到 0.5.33。 [#54](https://github.com/JadeWithinInk/SSMP/pull/54)

### 联机延时

- 命中、敌人招式和玩家动画可提前发送，无需等到下一次固定发送节拍。房主转发玩家动画时也可提前发送。
- 玩家位置恢复为每帧采样，此前在 60 帧下实际隔帧发送。
- 位置包带上玩家速度和停步信息，改善队友起步、转向和停步时的显示。位置修正时间上限从 0.2 秒降到 0.1 秒。
- 房间 ID 和 IP 直连下，默认发送档的重传超时下限从 200 毫秒降到 50 毫秒。已确定丢失的数据可以更早重传。

### Steam 房间 UDP 直连

- 直连时，命中和敌人招式等可靠数据也会通过 Steam 中继发送一份。接收端会去重，避免直连丢包时长时间等重传。
- 房主和客机互相打洞，双方都有公网 IPv6 时也会尝试通过 IPv6 直连。
- 直连失败或中途断开后会自动重试，不再整局停留在 Steam 中继；选存档时直连尚未就绪也会继续尝试。
- 直连比 Steam 中继明显更慢时继续使用中继。

### 更新器

- 修复 GitHub 仓库改名后，更新器能查到新版本却找不到安装包的问题。若旧包的 `UPDATE.bat` 报错，可下载本版 ZIP，解压后运行 `INSTALL.bat`。 [#53](https://github.com/JadeWithinInk/SSMP/pull/53)

## [0.5.32] - 2026-12-05

### 兼容性

- 房主和客机需要使用同一版本，请一起更新至 0.5.32。

### 战斗同步

- 队友已经打中泡泡等投射物时，如果你这边还没生成该物体，命中会等待最多 1 秒，并在物体生成后按顺序结算。 [#47](https://github.com/JadeWithinInk/SSMP/pull/47)
- 修复机杼舞者补同步随机选招时可能丢掉一拍的问题。 [#48](https://github.com/JadeWithinInk/SSMP/pull/48)
- 敌人动作落后时，可提前接过站桩等待或缩短部分前摇，减少下一招开始时的位置拉扯。前摇至少保留一半，按指定动画帧触发效果的招式照常播放。 [#49](https://github.com/JadeWithinInk/SSMP/pull/49)
- 修复高帧率下部分球形敌人刚起跳就被判定落地、两端动作因此错开的问题。 [#50](https://github.com/JadeWithinInk/SSMP/pull/50)
- 乌鸦横向追击时，两端使用决定出招的一方当时看到的玩家位置。 [#51](https://github.com/JadeWithinInk/SSMP/pull/51)

### 房间与首领开场

- 后进房间的玩家能看到队友已经压下的开门踏板和打开的门。监狱陷阱踏板会补同步踩住状态，避免在后来者那边重放陷阱。 [#46](https://github.com/JadeWithinInk/SSMP/pull/46)
- 在支持同步的首领挑战开场中，同房玩家会一起进入迎战演出，并在开打时恢复操作。倒在茧里的玩家保留倒地状态。 [#52](https://github.com/JadeWithinInk/SSMP/pull/52)

## [0.5.31] - 2026-12-04

### 兼容性

- 联机协议已更新。房主和客机需要使用同一版本 0.5.31。 [#38](https://github.com/JadeWithinInk/SSMP/pull/38)、[#40](https://github.com/JadeWithinInk/SSMP/pull/40)、[#43](https://github.com/JadeWithinInk/SSMP/pull/43)

### 新增

- Steam 房间自动探测公网 UDP 直连。房主和客机照常使用 Steam 邀请，无需填写 IP。探测失败或直连中断时继续使用 Steam 中继。 [#45](https://github.com/JadeWithinInk/SSMP/pull/45)
- 新增全队快速存读档。房主按 F5 保存，长按 F9 读档。也可从暂停菜单恢复上一份快速档，客机可向房主请求读档。 [#43](https://github.com/JadeWithinInk/SSMP/pull/43)
- 房主可在房间设置开启钢魂致死时询问回档。开启后，全队暂停等待房主决定是否恢复快速档。 [#43](https://github.com/JadeWithinInk/SSMP/pull/43)
- 新增游戏内问题反馈入口，可选择附带诊断信息。 [#44](https://github.com/JadeWithinInk/SSMP/pull/44)
- 联机地图自动显示自己的位置，玩家头像的描边使用各自的斗篷颜色。 [#27](https://github.com/JadeWithinInk/SSMP/pull/27)
- 新增红丝绣针队友指引，指向队友或通往队友房间的出口。共享位置的队友有多人时，可以选择追踪对象。 [#28](https://github.com/JadeWithinInk/SSMP/pull/28)
- 大厅和暂停菜单新增房间设置入口。房主可调整房间规则，所有玩家都能在暂停菜单调整个人设置。 [#31](https://github.com/JadeWithinInk/SSMP/pull/31)

### 调整

- 房间默认全员共享位置，无需装备罗盘。已有房主配置会自动启用这一默认值，之后保留房主重新作出的选择。 [#28](https://github.com/JadeWithinInk/SSMP/pull/28)
- 念珠借款移到暂停菜单的「念珠往来」。收到请求的玩家可以先继续战斗，暂停后再答复。 [#30](https://github.com/JadeWithinInk/SSMP/pull/30)
- 敌人的抓取、扑击和连砍按实际碰撞判定。多名玩家同时被抓时，各自在本机播放演出。 [#32](https://github.com/JadeWithinInk/SSMP/pull/32)
- 同房间玩家同步拼刀、弹反和暴击停顿。普通受伤仍会击退，联机时取消受伤者单独经历的短暂停顿。 [#38](https://github.com/JadeWithinInk/SSMP/pull/38)

### 修复

- 修复遭遇战大怪延迟死亡导致的提前结算。队友打出最后一击时也会播放结算慢放。 [#33](https://github.com/JadeWithinInk/SSMP/pull/33)、[#38](https://github.com/JadeWithinInk/SSMP/pull/38)
- 修正梦醒后的倒地姿态和过场中的头顶名字显示。 [#34](https://github.com/JadeWithinInk/SSMP/pull/34)
- 队友切换动作或倒地时及时收起灵丝风暴，避免迟到消息重新启动风暴。 [#35](https://github.com/JadeWithinInk/SSMP/pull/35)
- 敌人在关键招式起手时对齐位置，改善 Boss 节拍、血量、死亡朝向和中途加入时的状态同步。 [#36](https://github.com/JadeWithinInk/SSMP/pull/36)、[#40](https://github.com/JadeWithinInk/SSMP/pull/40)
- 普通悬挂落石由每位玩家在本机触发。同步房间机关的命中反馈和怪物出场，Boss 机关的后续瞄准采用场景主机记录的位置。 [#29](https://github.com/JadeWithinInk/SSMP/pull/29)、[#39](https://github.com/JadeWithinInk/SSMP/pull/39)、[#41](https://github.com/JadeWithinInk/SSMP/pull/41)
- 修正调试跳转的战斗入口、落点和 Boss 开场状态。 [#37](https://github.com/JadeWithinInk/SSMP/pull/37)

## [0.5.28] - 2026-12-02

### 修复

- 联机时，织针按房主出招时记录的目标位置瞄准，修复两边看到的针阵位置不一致的问题
- 修复落石等机关收到重复联机消息时多触发一轮的问题。连续施放的每一轮仍会正常出现

## [0.5.27] - 2026-12-02

### 新增

- 本分支首次发布 Windows 离线安装包，包含联机插件、加载器和斗篷改色。首页提供中英双语安装、联机和更新说明，安装器支持指定游戏目录

## 历史归档

[早期版本和上游改动记录](installer/CHANGES.txt)

[Unreleased]: https://github.com/JadeWithinInk/SSMP/compare/v0.5.38...main
[0.5.38]: https://github.com/JadeWithinInk/SSMP/releases/tag/v0.5.38
[0.5.37]: https://github.com/JadeWithinInk/SSMP/releases/tag/v0.5.37
[0.5.36]: https://github.com/JadeWithinInk/SSMP/releases/tag/v0.5.36
[0.5.35]: https://github.com/JadeWithinInk/SSMP/releases/tag/v0.5.35
[0.5.34]: https://github.com/JadeWithinInk/SSMP/releases/tag/v0.5.34
[0.5.33]: https://github.com/JadeWithinInk/SSMP/releases/tag/v0.5.33
[0.5.32]: https://github.com/JadeWithinInk/SSMP/releases/tag/v0.5.32
[0.5.31]: https://github.com/JadeWithinInk/SSMP/releases/tag/v0.5.31
[0.5.28]: https://github.com/JadeWithinInk/SSMP/releases/tag/v0.5.28
[0.5.27]: https://github.com/JadeWithinInk/SSMP/releases/tag/v0.5.27
