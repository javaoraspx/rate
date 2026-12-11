# RateMonitor

PingPong Flowmore 汇率采集、Redis 存储与 Windows 到价提醒。

```
Chrome（你手动登录、常驻汇率页）
   │  每 60s 读页面 DOM（不额外调接口）
   │  每 10min 自动刷新页面，防止登录过期
   ▼
浏览器插件 ──POST /ingest（汇率 + 余额）──► NAS 服务（Flask）──► Redis
                                             ▲
                                             │ GET /latest
                                     Windows 托盘程序
                  托盘汇率 / 任务栏文字条（汇率 + 余额）/ 悬浮窗 / 到价弹窗
```

## 目录

```
extension/                 Chrome MV3 插件（DOM 采集 + 上传）
server/                    NAS 接收服务（Flask + Redis + Docker Compose）
desktop/                   Windows 托盘程序（C# WinForms / .NET Framework 4.8）
  installer/               Inno Setup 安装包脚本
desktop-python-legacy/     旧 Python/PySide6 版源码（仅作历史保留）
.github/workflows/         GitHub Actions：Windows 构建 + Release
docs/                      部署与使用说明
```

## 1. NAS 服务

```bash
cd server
cp .env.example .env
# 编辑 .env：
#   REDIS_HOST / REDIS_PORT / REDIS_PASSWORD 指向你的独立 Redis 容器
#   INGEST_TOKEN 改成随机长串
docker compose up -d --build
curl http://127.0.0.1:18622/healthz
```

Redis 是独立容器时，`.env` 二选一：

```dotenv
# 推荐：分项配置，密码含 @ : / # % 也不用转义
REDIS_HOST=redis
REDIS_PORT=6379
REDIS_PASSWORD=你的密码
REDIS_DB=0
```

```dotenv
# 备选：完整 URL（密码含特殊字符时必须 URL 编码）
REDIS_URL=redis://:你的密码@redis:6379/0
```

- `rate-server` 和 Redis 在**同一个 compose 网络**：`REDIS_HOST` 填 Redis 的**服务名**（不是 `localhost`）。
- 在**不同 compose / 不同容器**：先把两个容器接到同一个 Docker 网络，`REDIS_HOST` 填 Redis 容器名；或者直接用 NAS 局域网 IP + Redis 映射到宿主机的端口。
- `localhost` / `127.0.0.1` 在 `rate-server` 容器里指向它自己，连不到 Redis。

接口：

| 方法 | 路径 | 说明 |
|---|---|---|
| POST | `/ingest` | 插件上传汇率与余额，需 Bearer token |
| GET | `/latest?pair=USD_CNY` | 桌面程序读取最新汇率与余额，需 Bearer token |
| GET | `/history?pair=USD_CNY&count=120` | 桌面程序读取历史汇率点，需 Bearer token |
| GET | `/healthz` | 无鉴权健康检查 |

Redis 键：`pingpong:rate:USD_CNY`（最新值）、`:meta`、`:history`（Stream）、`:heartbeat`（TTL 180s）。

## 2. Chrome 插件

1. 打开 `chrome://extensions`，开启“开发者模式”。
2. “加载已解压的扩展程序”，选择 `extension/` 目录。
3. 点插件图标 → 设置，填写 NAS 地址（如 `http://192.168.1.10:18622`）和 Token，并设置“显示小数位”（1–6 位，默认 3）、“采集间隔”（默认 60 秒，最小 30 秒）、“页面自动刷新间隔”（默认 600 秒，0 = 关闭）以及可选的“余额 CSS 选择器”。保存后立即生效。
4. 保存时会请求访问该地址的权限，点“允许”。
5. 保持 Chrome 登录 Flowmore，并常驻 `https://flowmore.pingpongx.com/main`。

插件只读取页面已渲染文字：汇率取 `.inverse-rate-text` / `.rate-p` 里的 `1 USD ≈ 6.6433 CNY`；余额从「总余额 / 可用金额 / 余额」文字或含 `balance` 的元素中识别，识别不到时在设置里填 CSS 选择器。默认每 60 秒上传一次汇率与余额，每 10 分钟刷新标签页保持登录；不会调用 PingPong 的接口。Chrome 角标最多 4 个字符，放不下时自动四舍五入（6.6696 → 6.67），完整精度看弹窗和悬停提示。

## 3. Windows 托盘程序

安装包从 GitHub Releases 下载：

```
RateMonitor-Setup-v1.4.0.exe
```

新版桌面程序用 C# WinForms 编写，目标框架 .NET Framework 4.8（Windows 10/11 自带），不再需要 PyInstaller 打包 Python 运行时，安装包从约 50 MB 降到几 MB。

安装后：

- 托盘图标显示当前汇率（按设置精度），悬停显示完整汇率、目标价和更新时间。
- **任务栏文字条**（默认开启）：在任务栏通知区域左侧显示 `USD/CNY 6.649 · 余额 12,345.67`，像系统时间一样常驻。Win10 会找到时钟窗口精确贴靠；Win11 找不到句柄时退回通知区域定位，并可在设置里用“任务栏右侧偏移”微调。自动隐藏任务栏时文字条会跟着隐藏。
- 右键菜单：任务栏文字条、悬浮窗、历史图表、设置、立即刷新、检查更新、打开日志目录、退出；文字条本身也支持右键隐藏或打开设置。
- 说明：这不是 DeskBand（Win11 已不支持第三方 DeskBand），是贴在任务栏上的透明置顶窗口，Win10/Win11 通用；极端情况下可能被其他置顶窗口覆盖。
- 桌面悬浮窗：默认在右下角，尺寸约 248×96，只显示币种、当前汇率和余额；可拖动、可关闭。
- 悬浮窗点右上角“图表”或右键“历史图表”才打开大图窗口（涨红跌绿）；右键还可直接切换“置顶到所有窗口”、打开设置或隐藏悬浮窗。
- 设置窗口同一时间只允许打开一个；重复点“设置…”会切到已打开的窗口，不会再弹出新实例。
- 设置里可配置“显示小数位”（1–6 位，默认 3）；托盘图标、菜单、悬停提示、悬浮窗和到价提醒都按该精度显示。
- 设置目标汇率后，当前价 ≥ 目标价会弹出托盘通知 + 置顶小窗；默认 30 分钟内不重复提醒。
- 启动时及每 24 小时检查 GitHub 最新 Release；发现新版本会询问并下载安装包，`/SILENT` 安装后退出当前进程。

配置保存在 `%APPDATA%\RateMonitor\settings.json`，日志在 `%APPDATA%\RateMonitor\app.log`。

## 4. 发布与版本命名

打 tag 触发 GitHub Actions（在 GitHub 的 Windows runner 上构建，不在本地编译）：

```bash
git tag v1.4.0
git push origin v1.4.0
```

产物：

- `RateMonitor-Setup-v1.4.0.exe`（Inno Setup 安装包）
- `RateMonitor-Extension-v1.4.0.zip`（插件打包）

版本号来自 tag；`desktop/Properties/AssemblyInfo.cs` 由工作流自动写入。安装包命名固定为 `RateMonitor-Setup-v<版本>.exe`，桌面程序的更新检查按这个前缀查找资产。

## 5. 安全

- `INGEST_TOKEN` 三处一致：`server/.env`、插件设置、桌面程序设置。
- Token 只保存在 NAS 环境变量、Chrome 本地存储、`%APPDATA%` 配置里；不进 Git、不进日志。
- 服务端只做汇率读写，不涉及换汇、下单、支付等写操作。
- 插件只读页面 DOM，不读取 Cookie，不调用登录接口。

## 6. 本地开发（不构建）

```bash
python -m py_compile server/main.py
node --check extension/background.js
node --check extension/options.js
node --check extension/popup.js
```

构建与打包只在 GitHub Actions 中进行。
