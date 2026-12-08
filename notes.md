## ⚠ 请先把 SteamTools 升级到 1.9 及以上

安装包内已换用官方最新 SteamTools 安装程序（1.9）。老版本 SteamTools 可能识别不了新版清单导致部署后不解锁 ——
主界面点【SteamTools】：未安装会引导一键安装，版本偏低会提示升级并可直接运行内置安装包；状态栏也会常驻提示当前版本。

## 本次更新（v1.6.3）

- **搜索框移到「拉取新游戏」下方**：右上角不再放搜索框；搜索框后新增【搜索】按钮，回车同样生效，Esc 清空。
- **新增筛选行**（单独一行）：`已拥有 / 未拥有`、`已注册 / 未注册`，每对互斥、两组取交集；「已拥有」按本人购买/入库的正版授权判定（家庭共享借入、破解安装都不算），并排除已到期/退款/撤销的授权。
- **新增「拉取时间」列**：取清单文件夹内文件的最晚写入时间，点表头可切换 最新/最旧 排序（与注册时间排序互斥）。
- 拉取 / 搜索 / 筛选三行统一列线，输入框与按钮上下对齐。
- 更新下载提速：6 线程 Range 分段并发，单连接限速场景下明显更快（上一版已合入，本次一并发布）。

---

## 📋 清单怎么用（完整流转）

清单 = 让 Steam 认出游戏的「户口（AppID/depot）+ 钥匙（depot 解密密钥）+ 版本（manifest）」：

```text
                ┌───────────── 获取清单（三条路） ─────────────┐
                ↓                 ↓                           ↓
         在线仓库拉取      从 Steam 提取（需拥有游戏）      导入清单包
      （输入 AppID 即可）（【清单收集】登录后提取）    （别人分享的 .gtm）
                └──────────────────────┬──────────────────────┘
                                       ↓
                         【部署到 Steam 解锁】→ 重启 Steam → 游玩
                                       ↓
                    【还原未破解】 · 【重新拉取/重新提取】随时更新
```

### 📤 清单收集与上传 —— 你的提取就是别人的清单源

**本工具内置清单上传**。把登录 Steam 后提取到的清单一键传到社区收集库，所有用户拉取时都会自动检索到它
—— **提取 → 上传 → 大家拉取** 的闭环，别人"未收录"的游戏，可能就差你这一份：

![清单收集与上传](https://raw.githubusercontent.com/liushengliuyun/GamerToolManager/master/docs/collect.png)

1. 工具栏【清单收集】→【登录 Steam】输一次账号密码（只存本机 refresh token）
2. 【从 Steam 提取】输 AppID/游戏名/链接，或【从已拥有列表选】→ 生成 [AppID] 文件夹
3. 勾选要贡献的清单集 →【上传选中】（令牌已内置，SHA 去重、只增不删、冲突保护）
4. **懒人路径【⚡ 一键收集全部】**：自动遍历账号拥有的全部游戏，已收录且一年内有更新的跳过、一年未更新的重新收集更新，逐个提取+上传，可中途【停止】，重跑自动续传
5. 上传后其他用户输入该 AppID 即可拉取到

### 📥 导入别人分享的清单包

![导入预览](https://raw.githubusercontent.com/liushengliuyun/GamerToolManager/master/docs/import.png)

从 Release 下载 `.gtm` 清单包 → 主界面点【导入清单】（或拖进主窗口）→ 预览确认 → 全选【部署到 Steam 解锁】：

| ① 从 Release 下载 | ② 主界面点【导入清单】 | ③ 全选 → 部署 |
|---|---|---|
| <img src="https://raw.githubusercontent.com/liushengliuyun/GamerToolManager/master/docs/import-step1-release.png" width="420"/> | <img src="https://raw.githubusercontent.com/liushengliuyun/GamerToolManager/master/docs/import-step2-import.png" width="420"/> | <img src="https://raw.githubusercontent.com/liushengliuyun/GamerToolManager/master/docs/import-step3-deploy.png" width="420"/> |

> 仅供学习交流，请支持正版游戏。
