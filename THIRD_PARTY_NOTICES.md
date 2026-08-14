# Third-Party Notices

## This project and the MV3 reference

Project source is distributed under the repository [MIT License](LICENSE), copyright (c) 2021 Halo.

The Manifest V3 migration was compared with [lindaoling/jable-download](https://github.com/lindaoling/jable-download), which carries the same MIT license and copyright notice. Its manifest shape and loading-order ideas were used as design references; the legacy URL-protocol execution code was not copied.

## N_m3u8DL-RE

[N_m3u8DL-RE](https://github.com/nilaoda/N_m3u8DL-RE) is licensed under the MIT License, copyright (c) 2022 nilaoda. This repository does not bundle it. The optional online installer downloads the pinned `v0.6.0-beta` Windows x64 release archive directly from the publisher's GitHub release and verifies the publisher-reported SHA-256 before extraction.

## FFmpeg

[FFmpeg](https://ffmpeg.org/) is primarily LGPL 2.1 or later, but a particular build may become GPL 2 or later depending on enabled components. This repository does not bundle a modern FFmpeg build. The optional online installer downloads the pinned x64 LGPL static build from the retained [BtbN FFmpeg-Builds release](https://github.com/BtbN/FFmpeg-Builds/releases/tag/autobuild-2026-07-31-14-10) and verifies the GitHub asset SHA-256 before extraction. BtbN's build scripts are MIT-licensed; the produced FFmpeg binary remains subject to its reported component licenses.

The transactional installer copies binaries only after matching explicit SHA-256 values. Hash verification is an integrity control, not a substitute for license compliance or source verification. Anyone redistributing an installed package must inspect the exact FFmpeg configuration and satisfy the corresponding LGPL/GPL source, notice and relinking obligations.
