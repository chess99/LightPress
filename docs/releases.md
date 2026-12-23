# 发布与更新

轻压面向 Windows 10 / 11 x64，运行环境为 .NET Framework 4.8。免安装包内含 `LightPress.exe`、`Usage.txt`、`LICENSE` 和 `THIRD_PARTY_NOTICES.md`。FFmpeg、FFprobe、ImageMagick 与用户配置独立于程序更新。

## 构建

在仓库根目录使用 Windows PowerShell 5.1 执行以下命令。

```powershell
.\scripts\build.ps1 -Test -Package
```

[VERSION](../VERSION) 是版本号的唯一来源，格式为 `主版本.次版本.修订号`。构建时会同步生成程序集版本、Windows 清单、程序属性和 ZIP 文件名。举例来说，版本 `1.7.1` 对应的文件位于 `dist\release\v1.7.1\`。

| 文件 | 用途 |
| --- | --- |
| `LightPress-v1.7.1-windows-x64.zip` | 解压后运行的免安装版 |
| `LightPress-v1.7.1-windows-x64.zip.sha256` | 手动下载后可用 `Get-FileHash` 核对的 SHA-256 |
| `latest.json` | 启用更新签名后生成，包含版本、包名及整个 ZIP 的签名 |

## 首次启用应用内安装

未配置密钥时，客户端可以检查更新、查看说明和打开 GitHub 下载页。要让用户能直接安装下一版，请在首次分发客户端之前配置密钥。已使用无公钥版本的用户需要手动安装一次带公钥的正式版。

1. 在可信的 Windows 设备上生成专用的 3072 位 RSA 密钥对。将示例路径改为仓库外仅自己可访问、尚不存在的目录。

   ```powershell
   .\scripts\new-update-key.ps1 -Directory 'D:\Private\LightPress'
   ```

2. 离线备份密钥。私钥文件是未加密的 Base64 文本，切勿提交、上传为构建产物或写入日志。
3. 打开仓库 **Settings → Secrets and variables → Actions**，先添加 Secret，再添加 Variable。

| 类型 | 名称 | 内容 |
| --- | --- | --- |
| Secret | `LIGHTPRESS_UPDATE_PRIVATE_KEY` | `lightpress.key` 的全文 |
| Variable | `LIGHTPRESS_UPDATE_PUBLIC_KEY` | `lightpress.pub` 的全文 |

构建时只嵌入公钥。发布作业在测试通过后才将私钥交给签名脚本。配置了公钥而私钥缺失或不匹配时，发布会失败。更新签名使用 RSA PKCS#1 v1.5 和 SHA-256，与 Windows Authenticode 代码签名相互独立。

## 发布正式版

[GitHub Actions 工作流](../.github/workflows/release.yml) 在拉取请求、推送到 `main` 以及手动运行时执行测试并上传构建产物，保留 14 天。只有向 `chess99/LightPress` 推送与 VERSION 完全一致的 `vX.Y.Z` 标签才会创建公开 Release。手动运行工作流可以先验包。

修改 VERSION，在 `docs/releases/vX.Y.Z.md` 中撰写更新说明，参见 [v1.7.1](releases/v1.7.1.md)。客户端直接以纯文本显示说明。缺少对应文件时，工作流会使用提交记录。将变更提交并推送到 `main`，确认构建通过后，在准备发布的提交上执行以下命令。

```powershell
$tag = 'v' + (Get-Content VERSION -Raw).Trim()
.\scripts\build.ps1 -Test -Package -Tag $tag
git tag $tag
git push origin $tag
```

发布后核对资产与 SHA-256，用带同一公钥的旧版检查更新，确认发布说明、安装重启和新版本号。应为后续修复递增版本，避免替换旧标签下的包。

## 客户端行为与恢复

- 自动检查默认关闭。开启后，启动时按 24 小时间隔访问 GitHub 最新正式版接口。设置、上次检查时间与跳过的版本保存在 `%LOCALAPPDATA%\LightPress\updates.json`。手动检查可重新发现已跳过的版本。
- 用户点击「安装并重启」后，轻压按所选标签下载清单和 ZIP，先用内置公钥验证 ZIP，再核对包内程序名称和版本。下载中关闭窗口可取消。扫描、处理或后台读取任务未结束时会阻止安装。
- 安装仅替换正在运行的程序，保留一份 `.previous` 备份。若无法启动新进程，程序会尝试恢复旧版。需要手动恢复时，退出轻压、移走新版，再将备份改回原文件名。目录只读或不支持文件替换时，可解压到新的可写目录。
- 删除公钥变量可停用后续发布的应用内安装。更换密钥后，旧公钥无法验证新签名，用户需从 [GitHub Releases](https://github.com/chess99/LightPress/releases) 手动安装一次新版本。
