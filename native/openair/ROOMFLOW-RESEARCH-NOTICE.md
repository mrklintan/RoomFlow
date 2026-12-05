# RoomFlow MF-C01 codec research modification

Changed 2026-10-25 from OpenAir f874469faf8228f4620abc3cfd3fecc19907bb0a.
Original LICENSE/copyright notices are unchanged; modifications are GPL-3.0-only.
The MF-C01 build retains real buffered AAC/RTP/client/TUI/fanout source for type checking.
AAC protocol support is separate from exclusive FDK/MF encoder selection; no fallback exists.
The original ALAC and FDK experiment patches/receipts remain separate historical controls.
MF prototype is documented 160 kbps; FDK control retains 256 kbps.
MF CLI/TUI commands reject before activation. Never execute this candidate or its tests in C01.
No COM/MF activation, capture, discovery, pairing, device, network, or audio source is exercised.
Queue and response deadlines cannot interrupt synchronous native calls. Before ANY future native
activation, an owned disposable helper with parent hard deadline needs separate accepted design.
Actual codec availability/format/priming/timing/stereo/multiroom/live offset remain unverified.
No Windows DLL is redistributed and no licensing/distribution clearance is granted.
