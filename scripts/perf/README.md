# scripts/perf/

`xaml-frame-analysis.wpaProfile` 由**本机**在启用 `perf_xaml.dll` 后用 WPA 手工导出，
不随仓库提交一个未经验证的 profile。

原因：WPA 的表名/列名必须与已安装 ADK 的 `perf_xaml.dll` 完全匹配。插件未启用时，
任何手写的 `.wpaProfile` 都无法被 `wpaexporter.exe` 验证（会报
`Unable to export ... Error exporting profile`），提交它只会制造“看着能用其实不工作”的假象。

## 生成步骤

1. 按 `docs/PERF-METHOD.md` 启用 `perf_xaml.dll`（改 `perfcore.ini` 后重启 WPA）。
2. 用 WPA 打开任一 capture 的 `trace.etl`。
3. 在 **System Activity** 底部点开 `Xaml Frame Analysis`，视图选 **All Xaml Info**。
4. **File → Save Profile As…**，保存到 `scripts/perf/xaml-frame-analysis.wpaProfile`。
5. `pwsh -File scripts/perf-wpa-crosscheck.ps1 -CaptureDir <capture>` 验证交叉校验能出数。

在此之前，`perf-wpa-crosscheck.ps1` 会输出 `WPA_CROSSCHECK=SKIP` 并打印上述步骤，
主口径（`scripts/perf-report.ps1` 的 ndjson 自算）不受影响。
