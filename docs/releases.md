# 发布与更新

轻压面向 Windows 10 / 11 x64，运行环境为 .NET Framework 4.8。免安装包内含 `LightPress.exe`、`Usage.txt`、`LICENSE` 和 `THIRD_PARTY_NOTICES.md`。FFmpeg、FFprobe、ImageMagick 与用户配置独立于程序更新。

## 发布正式版

正式版号只取自 Git 标签。在准备发布的提交上创建并推送一个新标签即可。以发布 1.7.2 为例，先确认当前提交包含准备上线的代码，再运行两条命令。

```powershell
git tag v1.7.2
git push origin v1.7.2
```

[GitHub Actions](../.github/workflows/release.yml) 会自动生成更新说明、构建并测试 Windows x64 程序、打包、验证签名配置，最后签名并创建 GitHub Release。客户端下次检查时就能发现新版。只有 `chess99/LightPress` 的标签推送会触发正式发布。推送 `main` 和提交 PR 只运行检查并上传构建产物，保留 14 天。

- 使用小写 `v` 加三段数字。每段范围为 0 至 65534，不能有多余前导零。`v0.0.0` 留给开发构建。预发布标签、带后缀的标签、重复或低于已有正式版的版本号都不会发布。
- 可以使用轻量标签或附注标签。标签指向的提交必须包含此工作流。发布后若需修复，请递增版本号，保留原标签和原包。
- 发布前可在 **Actions → Build and release LightPress → Run workflow** 填写 `preview_tag`，例如 `v1.7.2`。预览会使用该版本号编译并生成更新说明，可在运行摘要和构建产物中查看。它不会打标签、使用签名私钥或创建 Release。留空时只做普通构建。

## 更新说明和贡献者

工作流从上一次成功发布的正式版到当前提交收集变更，忽略合并提交和单纯的版本递增记录。常见中文提交标题及 `feat:`、`fix:`、`perf:`、`docs:` 等会按内容归类。首次发布使用完整历史。

工作流根据这段历史中的合并提交，匹配以 `main` 为目标的已合并 PR，按 GitHub 账号去重并致谢，排除仓库所有者和机器人。更新说明末尾附上完整变更链接。

如需手写说明，可在打标签前加入 `docs/releases/vX.Y.Z.md`，参见 [v1.7.1](releases/v1.7.1.md)。手写正文会替代自动分类列表，仍会补充贡献者和对比链接。应用内以纯文本显示前 2,000 个字符。

## 本地构建

在仓库根目录使用 Windows PowerShell 5.1 执行以下命令。

```powershell
.\scripts\build.ps1 -Test -Package
```

本地构建从当前提交可达的正式格式标签中取最高版本号。标签恰好指向当前提交时使用该版本，否则追加 `-dev`。没有 Git 或可用标签时使用 `0.0.0-dev`，界面显示「开发版」。可用 `-Tag v1.7.2` 在本地模拟指定标签，不会修改 Git 引用。

程序集版本、Windows 清单、程序属性、ZIP 文件名和更新清单均使用同一个标签派生的版本。以 `v1.7.1` 为例，产物位于 `dist\release\v1.7.1\`。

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

首次发布后，核对资产与 SHA-256。后续发布可用带同一公钥的旧版检查更新，确认发布说明、安装重启和新版本号。

## 客户端行为与恢复

- 自动检查默认关闭。开启后，启动时按 24 小时间隔访问 GitHub 最新正式版接口。设置、上次检查时间与跳过的版本保存在 `%LOCALAPPDATA%\LightPress\updates.json`。手动检查可重新发现已跳过的版本。
- 用户点击「安装并重启」后，轻压按所选标签下载清单和 ZIP，先用内置公钥验证 ZIP，再核对包内程序名称和版本。下载中关闭窗口可取消。扫描、处理或后台读取任务未结束时会阻止安装。
- 安装仅替换正在运行的程序，保留一份 `.previous` 备份。若无法启动新进程，程序会尝试恢复旧版。需要手动恢复时，退出轻压、移走新版，再将备份改回原文件名。目录只读或不支持文件替换时，可解压到新的可写目录。
- 删除公钥变量可停用后续发布的应用内安装。更换密钥后，旧公钥无法验证新签名，用户需从 [GitHub Releases](https://github.com/chess99/LightPress/releases) 手动安装一次新版本。
