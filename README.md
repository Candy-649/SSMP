# 丝之歌联机 · SSMP <img src="res/round_icon.svg" width="52" align="right" alt="">

**简体中文** · [English](README.en.md)

和好友一起玩《空洞骑士：丝之歌》，用房主的世界继续同一段冒险。Boss、机关和任务进度会同步，念珠、消耗品和装备搭配由各自保管。本分支基于 Extremelyd1 的 SSMP 和 Candy-649 的联机存档版本。

[安装包发布页](https://github.com/liangyuR/SSMP/releases) · [完整玩家手册](installer/INSTALL.txt) · [安装脚本](installer/install.ps1)

## 安装到 Windows

1. 退出游戏。在本分支 Releases 页的 **Assets** 中下载 `silksong-coop-mod-<版本号>.zip`，所有玩家使用同一个包。若页面尚无正式版，可使用维护者提供的同版本完整离线包。GitHub 的 **Source code** 压缩包缺少编译好的插件和加载器。
2. 将整个 ZIP 解压到一个普通文件夹，保留其中的 `SSMP`、`BepInEx_win_x64_*` 和 `PlayerColor` 文件夹。双击 **`INSTALL.bat`** 即可离线安装。若提示找不到游戏，在 Steam 库中右键游戏 → **管理 → 浏览本地文件**，把打开的目录粘贴到安装窗口。
3. 看到绿色的 **Done** 后，从 Steam 启动游戏。主菜单出现 **开始联机** 即可进入大厅。想确认安装位置，可在游戏目录找到 `BepInEx\plugins\SSMP\SSMP.dll`。

若有多个 Steam 游戏库，可以在**解压后的安装包目录**打开 PowerShell，指定要安装的那一份游戏：

```powershell
.\INSTALL.bat -GameDir "D:\SteamLibrary\steamapps\common\Hollow Knight Silksong"
```

## 第一次一起玩

1. 房主点 **开始联机 → Steam → 创建房间**，在等待室点 **邀请好友**。好友接受 Steam 邀请后，双方都点 **我准备好了**。
2. 房主选择要继续的存档。加入者首次游玩建议选**空存档槽**。如果选择已有存档，模组会先备份该槽，再按房主的世界对齐 Boss、任务和机关进度。想保留独立的单人进度，请另选槽位。
3. 下次继续时，由房主选回同一个世界。游戏中按 `Y` 打开聊天，输入 `/coopsave` 查看当前联机存档和队友，输入 `/help` 查看命令。

也可以使用匹配大厅的房间 ID，或在局域网通过房主 IP 和端口直连。[完整玩家手册](installer/INSTALL.txt)列出了各类连接方式、存档同步规则和恢复位置。管理员命令及 `/set` 设置项见[英文命令参考](README.en.md#command-and-settings-reference)。

房间默认全员共享位置，无需装备罗盘。旧房主升级后也会自动开启全员共享。之后房主如果调整共享设置，下次开房会沿用新选择。

房主可在游戏中打开 **暂停 → 选项 → 房间设置**，或在联机大厅打开 **设置 → 整个房间（房主定）**。在菜单里可以调整怪物血量、地图位置共享、头顶名字、队友皮肤、队伍、玩家互伤（PvP）及各类 PvP 攻击伤害。修改会保存到房主本机，并同步给当前房间的玩家。加入者可以查看房间规则。

需要借念珠时，打开 **暂停 → 选项 → 念珠往来**，选择队友和数量，发送请求。队友游玩时会自动看到借款人和金额，可以继续战斗，按暂停就会直接弹出「确认借出」和「婉拒」。如果已经打开暂停菜单，请求会直接弹出。还款时，在「念珠往来」中选中队友，点「还念珠」，可以分次归还。

屏边的红丝绣针可以帮你和队友会合。实心针指向同房但在屏幕外的队友，或当前房间里直通队友房间的出口。空心针表示队友在地图上的大致方位。只有一名队友共享位置时会自动跟随，多人共享时可在「念珠往来」中选择「选择绣针指引队友」。

## 更新与排错

| 遇到的情况 | 怎么做 |
| --- | --- |
| 更新到本分支的正式版 | 退出游戏，双击本分支安装包里的 `UPDATE.bat`。它会联网检查 GitHub Releases。旧包没有该更新器，或要首次补装斗篷改色时，下载新版完整包，解压后运行其中的 `INSTALL.bat`。 |
| 提示模组版本不同 | 房主和加入者都使用本分支的同一个安装包，再重新开房。 |
| 主菜单没有「开始联机」 | 核对游戏 EXE 同目录下是否有 `winhttp.dll`，再检查 `BepInEx\plugins\SSMP\SSMP.dll` 和日志 `BepInEx\LogOutput.log`。 |
| 想找回安装前的存档 | 安装器会尝试把已有存档备份到解压目录的 `save-backups\`，保留最近三份。删除安装包目录前，请先另存需要的备份。游戏内对齐存档前的备份另存在存档目录的 `ssmp\coop-backups\` 下。 |

## 项目来源

原版联机功能由 [Extremelyd1](https://github.com/Extremelyd1/SSMP) 开发，共享存档版本来自 [Candy-649](https://github.com/Candy-649/SSMP)。本分支安装包还包含 PDE26jjk 的 Player Color 斗篷改色插件及配套贴图。本分支的问题请反馈给本分支维护者，并附上复现步骤和相关玩家的游戏日志。

[项目许可证（LGPL 2.1 或更高版本）](LICENSE) · [Player Color 作者与授权说明](installer/vendor/player-color/CREDITS.txt) · [构建和打包说明](installer/README.md)
