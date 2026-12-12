# 著色器編譯

`ImageViewer/Effects/*.ps` 是預先編譯好的 Direct3D 9 位元碼（WPF `ShaderEffect` 只吃這種格式），
程式內嵌 `.ps`，執行時不需要編譯器。改了 `.hlsl` 之後要重新產生 `.ps` 並一起提交。

## Windows

安裝 Windows SDK 後用 `fxc.exe`：

```
fxc /nologo /T ps_2_0 /E main /O3 /Fo Sharpen.ps Sharpen.hlsl
```

## Linux（wine）

`fxc_host.c` 是一個呼叫 `D3DCompiler_43.dll` 的小程式，會同時印出反組譯結果與指令數。

1. 安裝 `wine64`、`mingw-w64`。
2. 從 NuGet 套件 `microsoft.dxsdk.d3dx`（9.29.952.8）取出 x64 的 `D3DCompiler_43.dll`，放在 `fxc_host.exe` 旁邊。
3. 編譯並執行：

```
x86_64-w64-mingw32-gcc -O2 -o fxc_host.exe fxc_host.c
wine fxc_host.exe Sharpen.hlsl main ps_2_0 Sharpen.ps
```

wine 若一啟動就 `free(): invalid pointer`，先 `mkdir -p /run/user/$(id -u)` 並設定 `XDG_RUNTIME_DIR`。
