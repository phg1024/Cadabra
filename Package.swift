// swift-tools-version: 6.0
import Foundation
import PackageDescription

// sherpa-onnx's C API and onnxruntime (dylibs) and llama.cpp (static, with Metal) are in Vendor/:
// ./fetch-deps.sh puts them there.
let root = URL(fileURLWithPath: #filePath).deletingLastPathComponent().path
let vendorLib = "\(root)/Vendor/sherpa-onnx/lib"
let llamaLib = "\(root)/Vendor/llama/lib"
// The shared core (Rust, core/), linked statically: core/build-mac.sh (build.sh runs it) puts only the .a here, so the
// linker can't pick the .dylib cargo also makes (for Windows' sake), which the app doesn't carry.
let coreLib = "\(root)/core/target/mac"

let package = Package(
    name: "Cadabra",
    platforms: [.macOS(.v15)],
    targets: [
        .systemLibrary(name: "CSherpaOnnx", path: "Sources/CSherpaOnnx"),
        .systemLibrary(name: "CLlama", path: "Sources/CLlama"),
        // The onnxruntime that comes with sherpa-onnx, called directly to get SenseVoice's per-frame scores.
        .systemLibrary(name: "COnnxRuntime", path: "Sources/COnnxRuntime"),
        .systemLibrary(name: "CCadabraCore", path: "Sources/CCadabraCore"),
        .executableTarget(
            name: "Cadabra",
            dependencies: ["CSherpaOnnx", "CLlama", "COnnxRuntime", "CCadabraCore"],
            path: "Sources/Cadabra",
            linkerSettings: [
                .unsafeFlags([
                    "-L\(vendorLib)",
                    "-L\(llamaLib)",
                    "-L\(coreLib)",
                    "-Xlinker", "-rpath", "-Xlinker", "@executable_path/../Frameworks",
                    "-Xlinker", "-rpath", "-Xlinker", vendorLib,
                ]),
                .linkedFramework("Accelerate"),
                .linkedFramework("Foundation"),
                .linkedFramework("Metal"),
                .linkedFramework("MetalKit"),
            ]
        ),
        .testTarget(
            name: "CadabraTests",
            dependencies: ["Cadabra"],
            path: "Tests/CadabraTests"
        ),
    ],
    swiftLanguageModes: [.v5]
)
