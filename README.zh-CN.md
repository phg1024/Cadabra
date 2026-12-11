<p align="center">
  <img src="docs/images/banner.jpg" width="640" alt="Cadabra">
</p>

<h1 align="center">Cadabra</h1>

<p align="center">
  <b>开口说，剩下的交给 AI。</b><br>
  给 Claude、Codex、ChatGPT 下指令，写代码、写文档、回消息：说出来比打字快三倍，而且声音只留在你的 Mac 上。<br>
  <a href="README.md">English</a> · 简体中文
</p>

<p align="center">
  <a href="https://github.com/phg1024/Cadabra/releases/latest"><img alt="下载" src="https://img.shields.io/github/v/release/phg1024/Cadabra?label=%E4%B8%8B%E8%BD%BD&color=6a5cf5&cacheSeconds=3600"></a>
  <img alt="macOS 15+" src="https://img.shields.io/badge/macOS-15%2B-black?logo=apple">
  <img alt="Apple 芯片" src="https://img.shields.io/badge/Apple%20%E8%8A%AF%E7%89%87-%E5%BF%85%E9%9C%80-black">
  <a href="LICENSE"><img alt="MIT" src="https://img.shields.io/badge/license-MIT-blue"></a>
  <a href="https://github.com/sponsors/phg1024"><img alt="赞助" src="https://img.shields.io/badge/sponsor-%E2%9D%A4-ea4aaa?logo=githubsponsors"></a>
  <a href="https://buymeacoffee.com/phg1024"><img alt="请我喝咖啡" src="https://img.shields.io/badge/Buy%20Me%20a%20Coffee-ffdd00?logo=buymeacoffee&logoColor=black"></a>
</p>

Cadabra（1.2 之前叫 MyWisper）是 macOS 菜单栏上的语音输入工具。按住快捷键（默认右 Option）说话，松开，文字就输入到你正在用的 App 里。语音识别用 [SenseVoice-Small](https://github.com/FunAudioLLM/SenseVoice)，经 [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) 在本机运行：不用注册账号，不走云端，完全不联网。

- **中文、英文、粤语、日语、韩语**，一句话里中英混说也行，自动识别语言。
- **快**：几秒钟的话，在 Apple 芯片上约 50 毫秒出字。
- **私密**：识别完全不联网；录音只在内存里，识别完就丢掉。
- **原生**：SwiftUI 写的，录音时屏幕底部有带实时波形的提示条，有历史记录，界面支持中文和英文，还有多套配色主题（Dracula、Nord、Solarized 等）。

<p align="center">
  <img src="docs/images/menu-light-zh.png" width="340" alt="菜单栏弹窗">
  &nbsp;
  <img src="docs/images/settings-zh.png" width="420" alt="设置">
</p>
<p align="center">
  <img src="docs/images/hud-recording-zh.png" width="560" alt="录音提示条">
</p>
<p align="center">
  <img src="docs/images/themes-zh.png" width="760" alt="配色主题">
</p>

## 安装

用 [Homebrew](https://brew.sh)：`brew install --cask phg1024/tap/cadabra`（Homebrew 可能先要你信任这个 tap：`brew trust phg1024/tap`），然后接着做第 2 步。或者：

1. 从 [Releases](https://github.com/phg1024/Cadabra/releases/latest) 下载 `Cadabra-x.y.z.dmg`，打开后把 **Cadabra** 拖进「应用程序」。
2. **第一次打开**：Cadabra 还没有用 Apple 开发者证书签名，所以第一次打开时 macOS 会拦下来（提示「Apple 无法验证…」）。点「完成」，然后打开 **系统设置 › 隐私与安全性**，往下拉到「安全性」，点 Cadabra 旁边的 **仍要打开**。只需要做一次。
   <br>或者在终端里运行：`xattr -dr com.apple.quarantine /Applications/Cadabra.app`
3. 欢迎窗口会请你授权两项：
   - **麦克风**：听你说话。
   - **辅助功能**：全局快捷键，以及把文字粘贴到光标处（模拟按 ⌘V）。

**Windows（预览版）**：从同一个 [Releases](https://github.com/phg1024/Cadabra/releases/latest) 下载 `Cadabra-x.y.z-windows-x64.zip`，解压后运行 `Cadabra.exe`（Windows 提示发布者未知时，点「更多信息 › 仍要运行」）。按住右 Alt 说话。它刚做出来，目前只在 GitHub 的 Windows 测试机上测过，详见 [windows/README.md](windows/README.md)。
4. 可选：设置 › 通用 › **登录时自动启动**。

需要 macOS 15 或更新版本，Apple 芯片（M1 或更新）。

## 用法

- **自适应**（默认）：按住快捷键说话、松开结束；或者短按一下开始，说完再按一下结束。
- 也可以换成左 Option、右 Command、左 / 右 Control 或 Fn。最省事的是 设置 › 通用 › **按键设置…**，然后直接按你想用的键。（用 Fn 的话，要在 系统设置 › 键盘 里把「按下 🌐 键时」设成「无操作」。）
- 按下快捷键约 0.12 秒后才开麦，所以 ⌃C、⌥E 这类组合键不会触发录音；刚按下快捷键（半秒内）就又按了别的键或点了鼠标，算作组合键，不录音。录音时或识别中按 **esc** 取消。
- 戴着 AirPods 之类的蓝牙耳机时，Cadabra 和 macOS 一样用耳机的麦克风录音。耳机要先切到通话模式，可能要几秒：录音条会先显示「正在打开麦克风」，好了再显示正在听。录音时耳机里的声音会变闷，Music 或 Spotify 会暂停，说完再接着放（可以在 设置 › 通用 里关掉；第一次 macOS 会问是否允许 Cadabra 控制它们）。想指定麦克风，在 设置 › 通用 › 麦克风 里选。
- 文字只粘贴到你说完话时所在的地方：如果中途切到了别的窗口，或者光标在密码框里，就只复制到剪贴板。没有辅助功能权限时，识别结果也只复制到剪贴板。
- **终端**（iTerm2、Terminal、Ghostty、WezTerm、kitty、Alacritty、Warp；Windows 上的 Windows Terminal、控制台、PuTTY 等）：说话时文字显示在提示条上，说完一次贴进去。终端是 shell 或 tmux 重画的屏幕，不是输入框，没法边说边把草稿打进去再改。
- 菜单栏弹窗里有最近的几条结果（点一下复制）；完整的历史在 **全部记录** 里，可以搜索。
- **偏向你的词**：模型拿不准时（「不许」还是 push？），会偏向你的常用词、你改过的英文词，以及光标附近文字里的人名和术语（聊天里同事的名字、代码里的变量名）；听得很清楚的不会被改。在 设置 › **词汇** 里。
- **用说话改文字**（要用纠错的本机大模型）：选中一段文字，按住 **右 ⌘** 说要怎么改（「翻译成英文」「写正式一点」「整理成三条」），松开后替换选中的文字；没选中文字时，就按你说的在光标处写一段。按键在 设置 › 通用 › 快捷键 里。
- **说中文，输入英文**（要用纠错的本机大模型）：在菜单里（或 设置 › 通用 › 纠错）打开 **翻译成英文**，每句话识别完都由本机模型完整翻译成英文再粘贴；本来就是英文的照原样，每句多花大约半秒。
- **越用越准**：文字输入后两分钟内在原处改掉识别错的词，或者在 全部记录 里右键一条 › 改正，Cadabra 都会记住。只记读音相近的改动（真的听错了），改写内容的不记。同样的错改过两次，以后就自动改好（被换掉的是普通英文单词时只做提示）；纠错模型也会参考你改过的地方。常用词和学到的改正都在 设置 › **词汇** 里。
- **按读音记词**（Mac，需要打开「保存录音，用来训练语音模型」）：大约每周一次，Cadabra 拿你存下的录音试一试：记住你说那些改正过的词时的声音，能不能比你的常用词和学到的改正多认对一些。每段录音只用其他录音里的样子去认。只有明显有用时，菜单里才会提示，点开是一份简短的报告和一个 **启用** 按钮。目前常用词已经认对了大部分，所以它很少会找到东西。设置 › **词汇** › 按读音记词 里能看到正在用的词，也可以现在就检查。
- 界面语言：设置 › 通用 › **界面语言 / Language**（跟随系统、简体中文、English）。

## 隐私

- 你说的话不会上网。唯一的联网是可选的：打开 **纠错**（设置 › 通用）并点「下载」后，Cadabra 从 Hugging Face 下载一次 Qwen 模型（固定版本，校验 SHA-256）。纠错本身在 App 里用 llama.cpp 运行。可选的 **Agent 键**（设置 › Agent）会把你说的话交给你装的 agent 插件；之后怎么处理由插件决定，插件只能访问它自己声明的地址（见 [docs/plugins.md](docs/plugins.md)）。**检查更新**（设置 › 关于）只在你点它时向 GitHub 问一下最新版本；也可以打开「每周自动检查一次」。它不会自己下载任何东西。除此之外 Cadabra 不建立任何连接，可以用 `lsof -i -a -p $(pgrep -x Cadabra)` 自己查。
- 用沙箱禁掉网络后识别结果完全一样，模型就在 App 里。
- 识别出的文字写进剪贴板时标成「仅本机」，不会经「通用剪贴板」同步到你的其他设备。粘贴后会恢复原来的剪贴板（可以关掉）。
- 存在磁盘上的只有：历史记录 `~/Library/Application Support/Cadabra/history.json`（只有你能读，可以关掉或清空）、从你的改正里学到的词 `learned.json`（只有改动的词）和偏好设置。打开 设置 › 通用 › **保存录音，用来训练语音模型** 后，每次听写的录音和最后的文字会存在 `Training/` 里，用来让模型适应你的声音。录音不会写到磁盘，除非你打开了 设置 › 通用 › **保存录音**（排查识别问题时用，存在历史记录旁边的 `Recordings/` 里）。
- 「关于」页里的 GitHub、Sponsor、Buy Me a Coffee 按钮，只有你点了才会用浏览器打开。

## 从源码构建

需要 Apple 芯片的 Mac，装好 Xcode（或 Command Line Tools），以及 Rust（`brew install rustup && rustup default stable`），用来编译 `core/` 里两个版本共用的核心。

```bash
git clone https://github.com/phg1024/Cadabra.git && cd Cadabra
./fetch-deps.sh        # 下载 sherpa-onnx 2.0.1 的库、从源码编译 llama.cpp 到 Vendor/，SenseVoice 模型到 models/（约 1GB）
./build.sh install     # 生成 build/Cadabra.app 并复制到 ~/Applications
```

第一次构建会在 `.signing/` 生成一张自签名的代码签名证书（不进 git）。macOS 把麦克风和辅助功能权限跟这张证书绑定，所以以后重新构建权限都还在。别删它。

测试：`swift test`（几秒钟，`build.sh` 会先跑一遍）。`CADABRA_LLM_TESTS=1 swift test` 还会让纠错模型跑一遍以前出过错的例子（要先在设置里下载模型）。没法自动测的部分（热键、粘贴、麦克风）见 [docs/manual-checks.md](docs/manual-checks.md)。

其他：`Cadabra --transcribe a.wav [--language zh]` 识别音频文件；`Cadabra --snapshot <目录> [en|zh]` 把界面渲染成 PNG。`./release.sh 1.0.0` 生成发布用的 DMG（钥匙串里有 Developer ID 证书时会自动公证）。

## 支持

Cadabra 是免费的。如果它帮你省了打字的时间，欢迎 [在 GitHub 上赞助](https://github.com/sponsors/phg1024) 或者 [请我喝杯咖啡](https://buymeacoffee.com/phg1024)。问题和建议请提到 [Issues](https://github.com/phg1024/Cadabra/issues)。

## 致谢和许可证

Cadabra 以 [MIT 许可证](LICENSE) 发布。

- 语音模型：**SenseVoice-Small**，来自 FunAudioLLM（阿里巴巴通义实验室），遵循 [FunASR 模型开源协议 1.1](https://github.com/modelscope/FunASR/blob/main/MODEL_LICENSE)；ONNX 版本由 sherpa-onnx 项目转换。
- [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx)（Apache-2.0）和 [ONNX Runtime](https://github.com/microsoft/onnxruntime)（MIT）。
- 可选的纠错用 [llama.cpp](https://github.com/ggml-org/llama.cpp)（MIT）；[Qwen4、Qwen3.6 或 Qwen3.5](https://huggingface.co/Qwen) 模型（Apache-2.0）只在你要求时才下载。

完整许可证文本在 [ThirdParty/](ThirdParty/) 目录和 App 包里。
