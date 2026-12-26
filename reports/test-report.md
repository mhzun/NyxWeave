# NyxWeave Test Report

- Date: 2026-12-05 17:58:17
- Configuration: Debug

## 1. Build
- build exit code: 0

## 2. Unit + Integration Tests (xunit)
- dotnet test exit code: 0
- summary: Passed!  - Failed:     0, Passed:    97, Skipped:     1, Total:    98, Duration: 4 s - NyxWeave.Tests.dll (net8.0)

## 3. Headless End-to-End Selftest (real binary)
- selftest exit code: 0
- passed 20/20 (all green)

| # | case | result |
|---|------|--------|
| 1 | 快照结构完整 | PASS |
| 2 | RPC 新建待办返回 id | PASS |
| 3 | 快照含新建待办 | PASS |
| 4 | 待办 status 为字符串枚举 | PASS |
| 5 | 设置已保存(双写模式) | PASS |
| 6 | 待办经 mock agent 完成 | PASS |
| 7 | 便签写入并可见 | PASS |
| 8 | 定时任务写入可见 | PASS |
| 9 | 定时任务立即执行无崩溃 | PASS |
| 10 | 健康检查 OK | PASS |
| 11 | 切回仅本地 | PASS |
| 12 | Agent 列表含 mock | PASS |
| 13 | Agent 列表含 codebuddy | PASS |
| 14 | AI 处理返回文本 | PASS |
| 15 | 同步RPC返回ok | PASS |
| 16 | 文件同步已落盘 | PASS |
| 17 | 文件快照含同步项 | PASS |
| 18 | 同步状态含文件通道 | PASS |
| 19 | 前端 index.html 存在 | PASS |
| 20 | 前端 folio.css 存在 | PASS |

## 4. GUI Smoke (screenshot)
- smoke exit code: 0
- screenshot: G:\File\Project\NyxWeave\reports\gui\window.png (31441 bytes)

## 5. UI Automation (real app feature walkthrough)
- ui-autotest exit: 0
- steps passed: 17/17, screenshots: 13

## 6. Real Cloudflare D1 Worker E2E
- worker-e2e exit: 0
- [worker-e2e] SUMMARY: 24 passed, 0 failed

## 7. Live Deployed Worker E2E (custom domain)
- live url: https://nyx.mhzun.top
- worker-live-e2e exit: 0
- [worker-live-e2e] SUMMARY: 15 passed, 0 failed

## Verdict
**ALL GREEN - 0 errors, 0 failures.**
