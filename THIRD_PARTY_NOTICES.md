# 外部组件与许可

轻压的源码和自制图标采用 [MIT 许可证](LICENSE)。分发轻压或其重要部分时，请保留版权声明和许可文本。构建脚本会把许可文本嵌入主程序，可在帮助窗口查看。

| 组件 | 用途与分发方式 | 许可信息 |
| --- | --- | --- |
| Microsoft .NET Framework 4.8、WPF、Windows Imaging Component | 使用 Windows 本机运行环境、编译器和图像编码服务 | [Microsoft .NET Framework](https://dotnet.microsoft.com/en-us/download/dotnet-framework/net48) 和 Windows 适用许可条款 |
| FFmpeg、FFprobe | 用户自行安装。轻压通过命令行启动独立进程，使用标准输出、标准错误及本地文件交换数据 | [FFmpeg 许可说明](https://ffmpeg.org/legal.html)。适用条款取决于具体构建及启用的外部库 |
| ImageMagick 7 | 可选的独立命令行程序，用于高级图片选项。由用户自行提供 | [ImageMagick License](https://imagemagick.org/script/license.php) |
| NVIDIA NVENC | 由用户安装的 FFmpeg 调用本机驱动进行 H.264、H.265 或 AV1 硬件编码 | [NVIDIA 驱动许可协议](https://www.nvidia.com/en-us/drivers/nvidia-license/) |

仓库和构建产物均不包含上述运行时、FFmpeg 可执行文件、编解码库、SDK 或驱动。可运行 `ffmpeg -L`、`ffprobe -L` 和 `ffmpeg -buildconf` 查看本机工具的许可与构建选项。若另行分发这些组件，请依据所选版本核对各自的再分发要求。
