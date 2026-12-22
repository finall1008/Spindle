## 留声 Spindle 0.3.8

修复高解析音频在蓝牙耳机下整个均衡器失效的问题。

- 恢复 `DefaultAudioSink` 默认浮点输出开关，避免 Media3 在高解析 PCM 分支中跳过自定义 `EqualizerAudioProcessor` 管线。
- 保留 0.3.7 的 5 ms 真前瞻限幅器、EQ 峰值余量拆分与 USB 耳机/音量键监听改进。

系统要求：Android 13 及以上。
