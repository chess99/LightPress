# 轻压 LightPress

Windows 本地图片和视频批量压缩工具。先按文件大小扫描，再通过试压找出压缩收益高的文件。使用方法和原件恢复步骤见 [使用说明](Usage.txt)。

- 运行环境为 Windows 10 或 11 x64、.NET Framework 4.8。图片编码使用 Windows Imaging Component。
- 图片统一输出 JPG，质量有 80、90、95 三档。视频使用 FFmpeg 的 H.265 NVENC，采用 VBR、CQ 21、P4。无可用 NVIDIA 编码器时仍可处理图片。
- 扫描和试压不修改源文件。保存默认写到原目录下的“轻压输出”。覆盖需要再次确认，原件移至“压缩前备份”，保留备份期间仍会占用空间。

## 构建与验证

在项目根目录用 PowerShell 运行。使用 Windows 自带的 .NET Framework C# 编译器，无需安装 Visual Studio 或下载 NuGet 包。

~~~powershell
.\scripts\build.ps1
.\scripts\build.ps1 -Test
.\scripts\build.ps1 -Test -Package
~~~

构建输出为 `dist\LightPress.exe`。程序依次在同目录的 tools、程序目录和 PATH 中查找成对的 ffmpeg.exe 与 ffprobe.exe。若没有这些工具，主程序可独立运行图片功能。

打包需要 PATH 中可用的 [Gyan Windows 静态构建](https://www.gyan.dev/ffmpeg/builds/)，保留原发行目录中的 LICENSE 和 README.txt。本次验证使用 FFmpeg 8.1.2 full_build。便携包 `dist\LightPress-1.0-win-x64.zip` 包含主程序、使用说明、两款独立命令行工具及其许可证、编译配置和源码链接。

测试使用临时生成的媒体样本，覆盖目录去重、扫描中止、质量档位、EXIF 方向、透明图、文件冲突、原件校验、回滚、视频抽样、音轨保留、停止编码和界面批处理。界面渲染样张写入 artifacts。未检测到 NVENC 时跳过硬件测试。在有 NVIDIA 显卡的机器上，可要求硬件测试必须通过。

~~~powershell
$env:LIGHTPRESS_REQUIRE_NVENC = '1'
.\scripts\build.ps1 -Test -Package
~~~

同时传入两个开关会额外校验 ZIP 解压后的所有文件，并在精简的 PATH 下再次运行测试、初始化便携包里的 WPF 窗口。

## 处理流程

| 文件 | 职责 |
| --- | --- |
| src/Library.cs | 遍历目录、过滤文件、记录扫描时的大小和修改时间 |
| src/Photo.cs | 读取图片、纠正方向、处理透明度、编码并检查 JPG |
| src/Video.cs | 检测编码器、分析媒体轨道、抽样或完整编码、校验与解码 |
| src/Processing.cs | 临时文件、原件检查、同名保护、备份和失败回滚 |
| src/Main.xaml、Window.cs、Jobs.cs | 原生窗口、筛选与选择、后台任务、进度和取消 |
| tests | 生成测试样本、界面渲染和端到端验证 |

长视频试压只取三段各 4 秒，估算值不用于决定是否替换原文件。正式保存前，程序在同一磁盘生成临时文件，对结果做完整校验，仅当新文件确实更小时才写入最终路径。停止时会结束当前编码进程，保留已完成的结果。

覆盖涉及先后两次文件移动。若第二次移动失败，程序会尝试将原件移回。断电、强制结束进程或外部程序占用路径时，仍需检查“压缩前备份”。
