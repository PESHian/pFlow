# Publication provenance

This repository starts with a reviewed source snapshot of pFlow for Mac 0.3.4 and Windows 0.1.8. The earlier development repository and its commit history remain private. This avoids publishing personal commit metadata or development artifacts while retaining the original code and license notices.

The public snapshot excludes demonstration media, user data, device access files, logs, build symbols, and private working notes. Required third-party notices ship in THIRD-PARTY-LICENSES.txt.

The Mac testing download is ad-hoc signed without a personal developer certificate. The universal Windows download combines separately built x64, ARM64, and x86 payloads, with one verified shared speech model. Release debug symbols and personal source paths are excluded; generic GitHub runner/toolchain paths may remain. Application-local Microsoft C++ runtime dependencies carry their own Microsoft terms and notices. Neither download is a notarized/Authenticode-signed production release.
