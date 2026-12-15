# BBDown 桌面版

[下载 Windows x64 应用包](https://github.com/zsl8945019/BBDown-Desktop/releases/latest) · [上游 BBDown 1.6.3](https://github.com/nilaoda/BBDown/releases/tag/1.6.3)

本项目是基于 BBDown 1.6.3 的非官方 Windows 客户端。下载 Release 中的 **BBDown-Desktop-v1.0.1-win-x64.zip**，完整解压后运行 `BBDown.Desktop.exe`。已包含 .NET 8 桌面运行时。

### 音视频合并

公开版不含 FFmpeg。首次下载前请选择一种方式。

- **合并为 MKV**：从 [FFmpeg 官网下载页](https://ffmpeg.org/download.html) 选择 Windows 构建，将解压得到的 `ffmpeg.exe` 放到程序目录下的 `Tools` 文件夹中。也可以将 FFmpeg 所在目录加入系统 PATH 后重启客户端。
- **分别保留视频和音频**：在「设置」中取消「使用 FFmpeg 自动合并音视频为 MKV」，点击「保存设置」。若已有任务因缺少 FFmpeg 合并失败，配置好 FFmpeg 后可以点击「继续 / 重试」。

## 使用

1. 在「新建下载」粘贴 BV 号、视频、番剧、合集或专栏链接，每行一条。输入停止 850 毫秒后自动解析。只粘贴愿意向 B 站请求的链接。
2. 左侧勾选要下载的分 P，普通多分 P 默认全选。单个视频属于 UP 主合集时，按接口返回顺序列出合集视频并只勾选当前投稿，点击「全选 / 取消」可批量选择。带明确 ep 编号或 ?p= 参数的链接只预选对应集或分 P。点击行可预览右侧封面、清晰度、音轨和字幕。当前选项应用于勾选的全部项目。跨视频建议使用自动选择，指定的编码、音轨或字幕缺失时会报错。
3. 在底部或设置页修改保存目录后会自动记住，重启继续使用。其他偏好请点击「保存设置」。队列按设置并发执行，选中行后可暂停、继续或移除。删除只移除记录，不删除磁盘文件。完成后以弹窗汇总，设置中可开启自动打开目录。
4. 账户窗口提供网页和 TV 扫码，也可手动输入自己的 Cookie。登录成功后，凭据和昵称通过 Windows DPAPI 按当前用户加密，保存在 %LOCALAPPDATA%\BBDownDesktop\session.dat。有效期从登录成功开始算 7 天，重启不续期，B 站可能提前撤销会话。点击昵称并选择「退出登录」可删除本地缓存。TV 模式使用原项目的 TV 接口。清晰度和字幕受账号、内容授权与平台返回结果限制。
5. 设置保存于 %LOCALAPPDATA%\BBDownDesktop\settings.json。代理留空跟随系统，设置代理后重启生效。请勿分享登录信息、二维码或未脱敏日志。

## 设计与目录

采用 WPF 和 .NET 8，使用系统文件夹选择器、数据绑定和异步任务。Windows 优先。若迁移 Avalonia，可复用轨道解析、下载及 FFmpeg 逻辑，需替换窗口、目录选择和系统进程调用。

- Desktop/MainWindow.xaml 定义四个页签、账户入口、列表和状态栏。
- Desktop/MainWindow.xaml.cs 负责预览、队列调度、设置与日志。
- Desktop/Media.cs 解析输入、分 P 与轨道，Desktop/Account.cs 实现登录。
- Desktop/DownloadJob.cs 实现分轨下载、断点续传、独立 SRT 文件和无转码 MKV 封装。
- Desktop/BBDownUtil.cs 从原命令行项目提取编号转换、WBI 与 TV 签名等方法。
- BBDown-1.6.3/BBDown.Core 通过 ProjectReference 直接引用。HTTPUtil 恢复 TLS 证书验证，禁用自动 Cookie，限制手动 Cookie 发送域。原始 zip 保留用于比对。
- Checks 提供窗口、HTTP Range、FFmpeg 和可选在线解析测试。在线测试会实际下载文件。批量压力测试使用本机生成的媒体和回环 HTTP 服务，包含一次 503 故障注入。测试结果保存在 Results 文件夹。release 为发布目录。

### 调用示例

```csharp
var parts = await Media.Resolve("BV1xx411c7mD");
var tracks = await Media.Read(parts.First(), subtitles: true);
var options = new Options(folder, null, null, null, "*", true);
var job = new DownloadJob(parts.First(), options);
await job.Run();
```

任务开始时重新请求所选分 P 的轨道地址。文件先写入独立 .partial 目录，完成后重命名。视频和音频按阶段估算进度，速度与剩余时间针对当前轨道。暂停使用取消令牌，元数据和字幕调用要等待上游返回。继续时请求 Range，服务器忽略 Range 则重写当前轨道。

## 构建、验证与打包

在 Windows 上安装 .NET 8 SDK 后，在项目根目录执行。源码包不包含 FFmpeg 二进制文件。批量测试需要自行将 ffmpeg.exe 放在 Desktop/Tools/ffmpeg.exe。合并测试需要在 PATH 中提供 ffmpeg.exe。打包公开版本请确保发布目录和 Desktop/Tools 中均无 FFmpeg 二进制文件。

```powershell
$dotnet = 'dotnet'
& $dotnet build BBDown.Desktop.sln -c Release
& $dotnet run --project Checks -- --merge
& $dotnet run --project Checks -- BV1xx411c7mD --merge
& $dotnet run --project Checks -- --online --login BV17x411w7KC
& $dotnet run --project Checks -- --online --multi BV17x411w7KC
& $dotnet run --project Checks -- --batch 200
# 逐个解码并生成验证清单，开发环境需安装 ffprobe
& ./Checks/Verify.ps1
& $dotnet publish Desktop -c Release -r win-x64 --self-contained true -o release
Copy-Item README.md release
Compress-Archive -Path release/* -DestinationPath BBDown-Desktop.zip -Force

```

## 范围与限制

支持可用的 DASH 视频和主音轨。尚未支持传统分段 FLV、交互分支选择、角色配音及跨进程恢复任务。退出后未完成的 .partial 目录保留，确认无用后可手工清理。专栏只提取可识别的正文视频链接，不归档文章。合集和番剧支持范围取决于上游接口。网络报错请核对系统代理和运行日志。此构建未签名。

## 许可与版权

保留原作者 Copyright (c) 2020 nilaoda 和随包 LICENSE（MIT）。分发副本或实质部分时保留版权及许可声明。随附 Notices 包含 Google.Protobuf 与 QRCoder 的许可。公开版不附带 FFmpeg、aria2c 或 MP4Box。FFmpeg 由用户另行安装，程序通过独立进程调用。B 站图标及商标归各自权利人所有，本项目与哔哩哔哩没有官方关联。源码许可不授予视频、字幕、封面等作品的使用权，请遵守平台条款和内容授权。
