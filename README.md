# AI最不可替代的关系

**AI Most Irreplaceable Relationship**

Windows 动态桌面客户端（WPF / .NET Framework 4.8），源码公开，采用《非商业禁分发源码使用许可 v1.0》（**非开源协议**，详见 [LICENSE](LICENSE)）。

> 本仓库只公开桌面客户端源码。网页前端、用户采集服务、服务端商业逻辑、AI 提示词、生图脚本、人物图片/视频素材均不在本仓库，也不在本许可授权范围内。工程内部代号沿用 `一口甜雅 / YiKouTianYa`；面向用户的名称统一为 **AI最不可替代的关系**。

## 客户端功能

- 动态桌面：角色挂在桌面壁纸层，桌面图标与任务栏保持可用；支持待机动作、托腮环视、站立注视、托腮注视、跨屏注视、拖拽注视、皱眉等交互动作。
- 注视映射：以 16×9 基准网格、每格 2×2 = 32×18（576 格）为唯一模数，设置页与运行时共用 `GazeMap` / 576 格映射表。
- 角色管理：导入/导出角色素材、标定面部锚点、套餐素材筛选（基础版 / 全屏幕版 / 实验室版）。
- 设置与更新：托盘设置、动作时间轴、注视网格调试、自动更新检查（从官网公开下载列表获取更新包）。
- 角色生成：设置页「角色生成」标签内嵌原有「生成我的角色 / 充值点数」页面结构：微信扫码或手机验证码登录科学装修网站账号（手机号未注册时验证后自动创建）、展示 AI 点数余额、选择套餐生成微信/支付宝付款二维码并自动轮询到账、填写参考照/风格/生成套别、生成定妆样张与整套角色素材（透明背景），标定面部锚点后自动应用并重新加载动态桌面。

## 明确不包含的内容

- **不包含方舟 API Key、提示词与服务端生成实现**：客户端只调用官网公开接口（账号登录、AI 点数充值下单/查单、角色生成代理与生成结果查询），模型调用、提示词拼装、模型白名单与扣点校验全部在私有服务端完成；客户端不含任何 API Key。
- **不包含网页前端与采集服务**（`web/` 不在本仓库）。
- **不包含提示词、生图脚本、人物素材**（`assets/videos` 仅保留运行所需的映射 JSON 与动作清单，不含人物图片/视频）。
- 账号与点数体系与科学装修网站共用；客户端不存储支付凭证，登录令牌用 Windows DPAPI 加密保存在本机 `account.dat`，可在「角色生成」标签退出登录。

## 匿名使用统计与隐私说明

客户端默认开启匿名使用统计（`UsageReporter`）：

- 上报内容：随机生成的匿名 ID（`%LOCALAPPDATA%\AI Most Irreplaceable Relationship\anonymous_id.txt`）、软件版本、当日累计使用秒数。
- IP 与归属地：请求到达官网遥测接口时，服务端自动记录请求来源 IP 地址，并解析为省/市级归属地写入数据库，用于地区分布统计；原始 IP 与归属地记录最长保留 90 天，到期自动脱敏清理（匿名统计字段保留），IP 归属地缓存 90 天后过期；客户端不额外采集、不上传设备定位信息。
- 上报时机与地址：启动、每 5 分钟、退出时 POST 到 `https://kexuezhuangxiu.com/api/public/kxcs/telemetry`。
- 客户端上报的 JSON **不采集**账号、手机号、系统用户名、文件路径、截图或设备定位等其他个人信息；服务端仅按网络请求来源 IP 记录 IP 地址及省/市级归属地用于使用统计。账号登录/充值与生成请求由用户主动操作触发，仅用于登录、支付到账与点数扣减。
- 可在设置页「常规 → 互动与显示开关 → 匿名使用统计」关闭；关闭后不再发送上报，服务端也不再收到该客户端的匿名统计与 IP 归属地记录。
- 日志与鼠标轨迹（`logs\mouse_trail_*.csv`，保留 7 天）**仅保存在本机、不上传**，可在设置中关闭鼠标轨迹；日志由用户自行导出发送客服。
- 网页端的访问统计与用户收集逻辑在闭源网页前端/服务端中，不在本仓库。

## 目录结构

| 路径 | 说明 |
| --- | --- |
| `src/YiKouTianYa.Saver/` | Windows 桌面端 C# WPF 源码（核心玩法、注视/动作、设置、更新、账号登录/点数充值/角色生成面板） |
| `src/YiKouTianYa.Saver/Assets/` | 应用图标与 Logo（品牌标识不随本许可授权） |
| `installer/` | Inno Setup 安装包脚本与签名脚本（需自备素材与签名证书） |
| `scripts/` | 版本号、素材 QA/同步、打包脚本 |
| `tests/YiKouTianYa.LogicTests/` | 逻辑测试（net48 控制台程序） |
| `assets/videos/` | `gaze_map.json`（576 格映射表）、`actions.json`、`action_frames.csv` |

用户数据目录：`%LOCALAPPDATA%\AI Most Irreplaceable Relationship`（程序安装在其 `Desktop\` 子目录，素材在 `videos\`，配置 `config.json`、登录令牌 `account.dat`（DPAPI 加密）、生成的角色 `characters\` 与日志 `logs\` 均在此目录）。

以下目录/文件**不在仓库**：`assets/videos/*.png|*.mp4` 人物素材、`prompts/`、`scripts/generate/`、`web/`、`backup/`、`dist/`、`PROJECT.md`（私有开发档案）。

## 账号、点数充值与角色生成

本客户端不内置静态收款码，账号、AI 点数充值与角色生成均对接官网 `https://kexuezhuangxiu.com` 的公开接口：

- 登录：设置页「角色生成」标签内支持微信扫码登录与手机验证码登录；账号与科学装修网站共用，未注册手机号验证后自动创建，登录令牌 DPAPI 加密保存在本机。
- 充值：`GET /api/public/ai/recharge`、`POST /api/public/ai/recharge/orders`、`GET /api/public/ai/recharge/orders/{orderNo}`；客户端内嵌展示套餐、微信/支付宝付款二维码并自动轮询到账，套餐、价格与扣点标准由网站后台配置。
- 生成：`GET /api/ai/usage`、`GET /api/ai/v2/catalog`、`POST /api/ai/images/generations`；提示词、方舟 Key 与扣点校验只在私有服务端，客户端仅携带登录令牌调用；生成结果保存到 `%LOCALAPPDATA%\AI Most Irreplaceable Relationship\characters\char_时间戳\` 并自动切换为当前角色。
- 本客户端不包含生成提示词、模型密钥与支付密钥；使用前需在网站后台开启 AI 点数充值与微信/支付宝支付渠道。

## 构建与测试

环境：Windows 10/11 x64、.NET SDK（.NET Framework 4.8 参考程序集）、PowerShell 7（`pwsh`）；打包另需 Inno Setup 6 与 Python 3.10+（`Pillow`，用于素材 QA）。

```powershell
# 桌面端编译（Release）
dotnet build src\YiKouTianYa.Saver\YiKouTianYa.Saver.csproj -c Release

# 逻辑测试
dotnet run --project tests\YiKouTianYa.LogicTests\YiKouTianYa.LogicTests.csproj -c Release

# 版本号同步（csproj 与 installer\YikouTianya.iss）
pwsh -File scripts\bump-version.ps1 1.1.35-open

# 素材 QA / 同步（需要自备 assets\videos 图片与视频）
python scripts\check-videos.py
pwsh -File scripts\sync-videos.ps1

# 打包（仅在需要发布安装包时）
pwsh -File scripts\打包.ps1
```

仓库内不含人物图片/视频素材；克隆后客户端可编译启动，但需要自行准备或从 Release 安装包获取素材并导入/放到素材目录。

## 许可与不适用范围

- 本仓库**源代码**采用《非商业禁分发源码使用许可 v1.0》（[LICENSE](LICENSE)，**非开源协议**）：允许个人使用、修改，并在修改版中接入你自己的生图 API；允许你使用本软件或修改版为他人提供生图、素材打包等服务并收取服务费；**禁止商业分发或销售本软件本身**（出售、出租、收费下载、捆绑销售本软件或修改版等），**禁止向第三方再分发本软件或修改版**。使用本软件前请阅读并遵守 LICENSE 全部条款。
- **历史版本说明**：在本许可发布前曾按 AGPL-3.0 发布的版本仍适用其当时的许可；自本许可发布后的新版本采用本许可。
- **不随本许可授权**：人物形象、人物图片/视频素材、素材包、品牌名称与 Logo（包括 `Assets/app.png`、`Assets/logo.png`，仅用于运行/构建本客户端的身份识别，不授予商标或品牌使用许可）、提示词、网页前端与服务端代码、付费服务内容。这些内容保留所有权利，未经作者书面许可不得单独复制、再发布或商用。
- 安装包签名脚本使用本机自签名证书，证书私钥不入库；其他电脑下载安装会提示未知发布者。
- 为兼容老版本升级，更新下载名称匹配、旧快捷方式/旧程序清理名单保留不动，不属于对外品牌显示。

## 更新与反馈

- 更新检查：客户端从 `https://kexuezhuangxiu.com/api/public/downloads` 读取公开版本列表。
- 本仓库为客户端源码公开仓库；商业服务端、网页前端与素材生成流水线由作者私有维护。
