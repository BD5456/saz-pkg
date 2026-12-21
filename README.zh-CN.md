# SAZ-PKG

**SAZ v3 `.pkg` 离线只读解包工具。MIT 开源，Windows x64 独立 EXE。**

无需 Python、游戏 EXE、在线服务或额外密钥。运行时已经打包。工具只读 `.pkg`，不启动游戏、不访问游戏进程、不改游戏文件，也不修改反作弊或系统设置。

[English README](README.md) · [格式说明](FORMAT.md) · [验证摘要](VALIDATION.md) · [MIT 许可](LICENSE) · [第三方致谢与许可](THIRD_PARTY_NOTICES.md) · [完整致谢](ACKNOWLEDGEMENTS.md)

## 最快使用

1. 从 [Releases](../../releases) 下载并解压 Windows x64 ZIP 到游戏目录以外的位置。
2. 双击 `SAZ-PKG.exe`，或把一个 `.pkg` / 包目录拖到 EXE 上。
3. 在中文控制台菜单选择「解包」，指定与游戏源目录分离的输出文件夹。
4. 只要模型、纹理、材质时，可输入筛选 `*.ltb;*.ltc;*.dtx;*.mtr`；留空表示全部。

**`.pkg` 的原始文件名必须保留**；父目录可以改变。资源内容密钥与原始文件名有关。

## 命令行

```powershell
# 查看信息（只读索引，不等于正文已校验）
.\SAZ-PKG.exe info "D:\Games\SAZ\Game"

# 完整校验全部正文，不落地原素材
.\SAZ-PKG.exe verify "D:\Games\SAZ\Game" --report "D:\SAZ-verify.json"

# 提取模型、纹理、材质，保持游戏相对路径和大小写
.\SAZ-PKG.exe extract "D:\Games\SAZ\Game" --out "D:\SAZ-assets" `
  --include "*.ltb" --include "*.ltc" --include "*.dtx" --include "*.mtr" --resume

# 输出 JSON 清单，便于后续转换脚本使用
.\SAZ-PKG.exe list "D:\Games\SAZ\Game" --json
```

全部参数见 `SAZ-PKG.exe --help`。

- `--include` 可重复，多条件为 OR；`--exclude` 优先排除；不区分大小写，`*` 也匹配路径分隔符。
- 默认合并所有包的游戏相对路径。存在同名/大小写冲突时拒绝；必要时用 `--per-package` 分包输出。
- 目录默认不递归；`--recursive` 显式开启递归，不跟随 reparse point。
- `--workers` 默认最多 4 个包并行；机械盘可以改为 `--workers 1`。
- `--hash-packages` 将源包 SHA-256 加入报告，需要额外读取源包。
- `--report` 不覆盖旧报告。需要再次运行时换一个报告文件名。
- `--max-file-mib` 默认 2048 MiB，`--max-total-gib` 默认 64 GiB。索引另有限制：单包 128 MiB / 250,000 条目，全次 512 MiB / 1,000,000 条目。
- 验证或解包时筛选不到任何资源会明确报错，而不是宣称正文验证成功。
- `Ctrl+C` 请求取消；已有且验证通过的输出保留。提交是**单文件级**的，不是整个目录事务。强制结束进程或断电可能留下 `.sazpkg-*.tmp`，它们不是已验收资源；正常报错或取消会清理当前临时文件。
- 返回码：`0` 成功，`1` 数据或 I/O 错误，`2` 参数错误，`130` 已取消。

每个输出文件先写临时文件，**原始大小和 MD5 一致才原子发布**。损坏数据不会以正式文件名留在输出目录。不覆盖已有文件；断点续做选择 `--resume`，它会重新核验已有文件的大小和 MD5，而不是盲目跳过。

## 验证范围

实测安装集：**104 个文件 = 100 个有效 v3 包 + 4 个零字节占位文件**；有效资源 **41,382 个**，原始资源数据总量 **14,718,775,023 字节**。全量解密/解压后逐个大小与 MD5 校验，全部文件实际落盘后又由独立 Python 程序逐文件重读复核，零缺失、零多余、零失败。详见 [VALIDATION.md](VALIDATION.md)。验收所用游戏包和提取结果不随仓库或发行包分发。

真实包只出现 flags `6` / `7`，chunk size 与 digest count 均为 0；其中 83 个空资源无正文，即使 flags 含压缩位也没有 zlib 流。这与零字节 `.pkg` 占位文件是两回事。

支持并用合成数据交叉测试了 flags `0..7` 的无加密、整段、头部及叠加加密组合。**不声称兼容所有历史/未来版本。** v4、未知标志、分块摘要加密、另一种数字 key mode、非零 IV 未获本安装集验证；前几类会明确拒绝，后者会在校验处失败，不输出猜测结果。

`.ltb`、`.dtx`、`.mtr` 等按原始内容提取，**不做模型导入、纹理转换、重封包，也不做游戏内运行验证**。MD5 用于格式完整性检查，不是来源签名或安全认证。请勿直接执行提取到的 DLL 或脚本。

## 路径与数据保护

拒绝路径穿越、绝对/UNC 资源路径、ADS、Windows 保留设备名、危险末尾字符、输出重名、文件/目录碰撞，以及源/输出目录树重叠。

Windows 输出端拒绝 junction、symlink、reparse point；持有父目录句柄，临时文件在保持独占打开的情况下通过句柄原子改名，且不替换已有目标。并发创建目标文件和父目录改名的竞争条件均有合成回归测试。

不需要管理员权限。测试环境不允许创建**文件**符号链接，因此对应的 2 项测试会记录为 skipped；目录 junction 拒绝与句柄竞争保护有实际测试。不要为测试启用提权或关闭安全设置。

发行 EXE 未做 Authenticode 签名。请核对 `SHA256SUMS.txt`，或从附带源码自行构建；不要为本工具关闭系统安全防护。

## 构建与测试

源码仅使用 .NET 标准库和 Win32 文件 API，没有第三方 NuGet 业务库。构建依赖 .NET 8 SDK；应用运行时固定为 `.csproj` 中的 8.0.30。构建脚本会从 Microsoft 的 NuGet 源获取缺少的运行时或宿主包，**工具本身运行时不联网**。

```powershell
# 在源码根目录运行，生成自包含 Windows x64 单文件 EXE
powershell -NoProfile -File .\scripts\build.ps1

# Python 3.10+；测试样本由独立参考编码器生成，不含游戏素材
python -X utf8 -B .\tests\test_tool.py --exe .\dist\SAZ-PKG-1.0.0-win-x64\SAZ-PKG.exe
```

测试在 `research/test-runs/<随机ID>` 留下隔离样本和 JSON 结果，不递归删除用户数据。可用 `--work-root` 改到其他位置。`research`、游戏文件、反编译输出、临时素材不属于发行内容。

## 许可与边界

工具原创代码：MIT，见 [LICENSE](LICENSE)。随附 .NET 运行时的许可和第三方声明在发行包的 `licenses` 目录。算法背景、致谢与来源范围见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)：本工具没有打包第三方 SNOW/AES 实现代码，SNOW 2.0 仅作为公开算法设计背景署名。游戏素材不随工具发布，素材使用和再分发须遵守各自许可；工具开源不代表游戏素材开源。本工具用于你合法持有的游戏副本与互操作性、mod 制作和研究。
完整的贡献者、算法设计者、标准、工具与社区致谢见 [ACKNOWLEDGEMENTS.md](ACKNOWLEDGEMENTS.md)。
