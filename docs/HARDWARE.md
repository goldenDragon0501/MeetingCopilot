# Hardware compatibility report

Measured on 2026-12-02. This describes the **development VPS** where the benchmarks ran. It is **not** the computer
where you will run AIVoice Copilot during calls, which is likely faster: real cores, no other tenants, and possibly
a GPU. Every benchmark in `docs/benchmarks/` comes from this VPS.

## Development VPS

| Item | Value | Source |
|---|---|---|
| Platform | QEMU/KVM virtual machine ("Standard PC i440FX + PIIX") under a hypervisor | `Win32_ComputerSystem` |
| CPU | AMD EPYC Processor (with IBPB), 2.8 GHz | `Win32_Processor` |
| Cores | 6 virtual CPUs, 6 logical processors (no SMT exposed). The physical host cores are unknown. | `Win32_Processor` |
| Instruction sets | SSE4.2, AVX, AVX2, FMA, F16C; **no AVX-512**. llama.cpp selects its `haswell` CPU backend. | llama.cpp `load_backend` |
| Caches visible to the VM | L2 3 MB, L3 8 MB | `Win32_Processor` |
| RAM | 12.0 GB total, about 4.4 GB free when idle | `Win32_OperatingSystem` |
| GPU | **None.** "Microsoft Basic Display Adapter", 0 MB VRAM | `Win32_VideoController` |
| Vulkan loader | `vulkan-1.dll` present, but there is no Vulkan-capable GPU | file check |
| CUDA | Not present (`nvcuda.dll` missing) | file check |
| Background load | **29–46% CPU before any of our processes start** (remote-desktop tools UltraViewer and RustDesk, Chrome, Incogniton, VS Code). It rises to 49–100% during runs. | `LoadPercentage`, process list |
| Host contention | During benchmarks Windows often reported 100% load while all processes together used about 5 of the 6 vCPUs (5-second per-process sampling). This indicates the hypervisor did not deliver all of the VM's CPU time. | per-process CPU deltas |
| OS | Windows Server 2025 Datacenter 10.0.26100 | – |

### Inference backends available here

| Backend | Status on this VPS |
|---|---|
| llama.cpp CPU (AVX2 `haswell` build, chosen automatically at runtime) | **Works.** It is the build bundled with the app. |
| llama.cpp Vulkan (GPU) | Cannot be used: no GPU. **Not tested.** |
| llama.cpp CUDA (NVIDIA) | Cannot be used: no NVIDIA GPU or driver. **Not tested.** |
| CPU/GPU hybrid offload | Cannot be used: no GPU. **Not tested.** |
| ONNX Runtime CPU (speech, sherpa-onnx) | **Works.** |

### What the shared load means for the numbers

The same model and settings gave 15 tokens/s in one run and 5.5 tokens/s in another, minutes apart, because other
processes on the VPS compete for its 6 vCPUs. The v0.4 benchmarks therefore:

- interleave candidates (round-robin, five rounds) and compare **medians**;
- report the CPU load at the time of each measurement;
- report the variation, not just one number.

## Your computer

The app has no way to measure your computer from here.

Open **Settings → AI**. The app also warns at session start when:

- the Visual C++ runtime is too old;
- the speech provider falls back to Whisper.

Rough guidance from the measurements, to be confirmed on your own computer:

| Your computer | Suggested mode |
|---|---|
| 4 cores, no GPU | Maximum Speed (Zipformer speech for English, smallest model) |
| 6–8 cores, no GPU | Balanced |
| 8+ cores, or a GPU with Vulkan (AMD, NVIDIA, Intel Arc) | Balanced or Maximum Quality. **GPU speed was not tested** (there is no GPU here). |

**Known issue in 0.4.0:** the app always uses the CPU engine bundled with it, even when the GPU (Vulkan) engine is
downloaded, so GPU layers have no effect. This is fixed from 0.5.0.

**To measure your own computer**, run `tools\hardware-benchmark\Run-Benchmark.cmd`. It needs no developer tools.
It measures the answer model on your CPU (and GPU, if the Vulkan engine is downloaded) and recommends a mode. See
[tools/hardware-benchmark/README.md](../tools/hardware-benchmark/README.md). Then check the whole app in real calls
with [REAL-CALL-VALIDATION.md](REAL-CALL-VALIDATION.md). The developer tools used for the benchmarks are described
in [benchmarks/README.md](benchmarks/README.md).
