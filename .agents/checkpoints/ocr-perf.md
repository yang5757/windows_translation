# OCR 性能优化 · codex/performance-optimization

- DONE 基线为 21385e4，与主分支一致。起始工作区干净。按第一阶段验证 OCR 分配、CPU、内存及图像复用，保持模型、目标语言和覆盖位置。
- DONE 在 .NET 9 Release 上新增独立基准 tools/OcrBenchmark。中英 PP-OCRv5，桌面 1280×720、暗色 879×460、短句、中英混合四组，OCR 输出含文本、边界及置信度。
- DONE RapidOcrNet 4.2.0 使用连续内存访问。直接升级后桌面分配降至 17.88 MiB，但短句 CPU 有回退，混合负载后进程私有内存增至约 825 MiB。关闭 CPU arena 和算子内线程自旋后再测。
- DONE 解码复用测试在旧路径清空 PNG 后于二次解码失败。改为请求级 SkiaOcrFrame 后，深色布局、文字框及取消测试通过。Core 保留原先两步的默认实现，WinRT 保持 PNG 输入。
- DONE 三轮交替测量，桌面热耗时 782.2 → 586.8 ms，单次 CPU 2661.5 → 1592.0 ms。混合负载结束时进程私有内存 760.3 → 263.0 MiB。四组 26 个框均与旧版文字、坐标一致。附带拉丁模型检查通过。长跑的 Gen2 回收频率值得跟踪。见 [基准报告](../../tools/OcrBenchmark/README.md)。
- DONE dotnet restore WindowsTranslation.sln 后在 Release 和 Debug 分别执行 dotnet build WindowsTranslation.sln --no-restore 和 dotnet test WindowsTranslation.sln --no-build（各带 -c 配置），各 53/53 通过。通过独立 PowerShell 进程加载 Release 程序集，九行 OCR 中途取消后同引擎重试成功。
- [任务](../tasks/active.md) · [交接](../tasks/handoff.md) · [审计](../audit/ocr-perf.tsv)
