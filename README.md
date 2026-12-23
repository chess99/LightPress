# 轻压 · LightPress

在 Windows 上找出值得压缩的图片和视频。扫描一次就能反复调整大小门槛。想节省空间，可以直接试压。想检查疑似放大的图片或重复补帧的视频，可以先对勾选项做冗余分析。

![轻压窗口，使用示例数据展示文件大小、码率和试压结果](docs/results.png)

## 快速开始

1. 在 Windows 10 或 11 x64 上获取完整仓库，双击 [LightPress.cmd](LightPress.cmd)。启动脚本使用系统自带的 .NET Framework 4.8 编译器，生成并运行 `dist\LightPress.exe`。无需安装 Visual Studio、NuGet 或 Node.js。
2. 将一个照片或视频文件夹拖到窗口，或勾选本地磁盘，点击「开始扫描」。默认显示不小于 5 MB 的图片和不小于 100 MB 的视频。「显示全部」可清除筛选，「扫描明细」列出排除规则与读取失败的位置。
3. 选中几个大视频，点击「读取码率」。列表会按码率降序排列，文件名下会显示编码、分辨率、帧率和时长。未勾选视频时会读取当前列表内所有待处理视频。
4. 可选步骤。勾选图片或视频，点击「冗余分析」。点击每行的分析结果查看依据。选择「待复核」后点击「只选待复核项」，可以把勾选范围缩小到有线索的文件。
5. 点击「试压所选」。预计能节省至少 5% 的文件会进入「可省 ≥5%」列表。核对底部的已选数量后，点击「开始压缩」。

**默认保留原件。** 副本写入原目录下的「轻压输出」。开启覆盖后，程序会将原件移到「压缩前备份」。保留原件或备份期间，存储占用会增加。请先抽查结果并另做可靠备份，再自行决定是否清理原件。详见[格式、保存和恢复说明](Usage.txt)。

## 本机依赖

| 功能 | 需要的本机组件 |
| --- | --- |
| 文件扫描、筛选和排序 | Windows x64 和 .NET Framework 4.8 |
| 图片分析、试压与保存 | Windows Imaging Component，可选格式取决于已安装的图像解码器 |
| 读取码率 | `ffprobe.exe`，无需 NVIDIA 显卡 |
| 视频冗余分析 | `ffmpeg.exe`、`ffprobe.exe`，无需 NVIDIA 显卡 |
| 视频试压与保存 | `ffmpeg.exe`、`ffprobe.exe`、支持 H.265 NVENC 的 NVIDIA 显卡和兼容驱动 |

仓库及构建产物均不含 FFmpeg。程序从系统 `PATH` 查找两个独立命令行工具。已有 [FFmpeg](https://ffmpeg.org/download.html) 的机器可在 PowerShell 中检查环境。

~~~powershell
Get-Command ffmpeg.exe, ffprobe.exe
ffmpeg -hide_banner -encoders | Select-String hevc_nvenc
~~~

若工具没有加入 `PATH`，可以为当前进程指定安装目录。请将示例路径换成包含两个可执行文件的目录。显式指定目录后，轻压只查该目录。

~~~powershell
$env:LIGHTPRESS_FFMPEG_DIR = 'D:\Programs\ffmpeg\bin'
.\LightPress.cmd
~~~

启动时会用一帧测试画面验证编码器。右上角显示检测状态，点击帮助可查看工具路径或失败原因。所有扫描与处理都在本地完成。

## 如何判断收益

- **大小和码率**用于缩小候选范围。相同码率下，4K 运动画面与静态录屏可能有完全不同的压缩潜力。读取码率不会触发转码，也不会把文件标成高收益。
- **冗余分析**只读抽样，查看缩小后还原的细节变化、周期性插值线索、当前 JPEG 量化参数及运动片段中的规律重帧。结果不改变输出尺寸和帧率，无法证明原始分辨率、原始帧率或历史 JPEG 质量。详见[分析方法与适用范围](docs/analysis.md)。
- **试压**使用当前压缩设置。图片和不超过 30 秒的视频完整试压。长视频在时长的 15%、50%、85% 附近各取 4 秒估算。带 ≈ 的结果可能有偏差。
- **保存**使用完整编码后的实际大小。仅保存体积变小且校验通过的文件。5% 是试压筛选门槛，手动勾选时也可以处理收益较低的文件。

## 开发与验证

在仓库根目录用 PowerShell 运行。每次修改源代码后重新构建即可。

~~~powershell
.\scripts\build.ps1
.\scripts\build.ps1 -Test
~~~

测试在 `build` 下创建临时样本，包含 8,000 个文件的逐路径比对、超长路径、重叠目录、隐藏目录、动态筛选、原件保护、回滚和窗口渲染。界面样张写入 `artifacts`。硬件不可用时跳过相关视频集成测试。若要强制验证 NVENC，可使用以下命令。

~~~powershell
$env:LIGHTPRESS_REQUIRE_NVENC = '1'
$env:LIGHTPRESS_LARGE_FIXTURES = '1'
.\scripts\build.ps1 -Test
~~~

第二个开关会额外生成一张 9,600 万像素的 JPG 和一段由 720p 放大到 4K 的测试视频。需要本机有 FFmpeg 和 FFprobe。视频集成测试还用到 FFmpeg 的 libx264、AAC、lavfi 和显示旋转选项。已在 FFmpeg 8.1.2 和 RTX 4060 Ti 上验证。若遇到扫描数量异常，提交问题时请附上文件类型、大小下限和脱敏后的扫描明细。

## 许可

轻压源码与自制图标按 [MIT 许可证](LICENSE) 发布。外部运行环境、媒体工具和驱动各自遵循[对应许可](THIRD_PARTY_NOTICES.md)。
