# 音频逻辑回归

从项目根执行 `dotnet run --project Tools/AudioModuleTests/AudioModuleTests.csproj`。

使用本机 .NET 10 SDK，无第三方测试依赖。直接编译实际缓存、声源代理、作用域、限流与空间参数源码，使用可控的加载句柄和声源替身制造加载延迟、回调重入和目标销毁。

这是纯 .NET 的逻辑回归：没有替代 Unity 编译、真正 AudioSource/Listener 输出、YooAsset 原生卸载或 Editor 试听验证。门面与通知队列需由本项目 Unity 另外验证；替身不测试听感、目标旋转缩放或资源包内容。
