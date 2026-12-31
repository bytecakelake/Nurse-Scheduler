# Third-Party Notices

The project's own source code is licensed under Apache-2.0 (see `LICENSE`).
The materials below are bundled in this repository and remain under their own
licenses.

## Pretendard font (`NurseScheduler/Assets/fonts/Pretendard/`)

- Copyright (c) 2021, Kil Hyung-jin (https://github.com/orioncactus/pretendard),
  with Reserved Font Name 'Pretendard'. Includes glyphs derived from Adobe
  Source Sans/Source Han Sans, copyright Adobe, with Reserved Font Name 'Source'.
- License: SIL Open Font License 1.1. The full text is in
  `NurseScheduler/Assets/fonts/Pretendard/LICENSE.txt`.
- The fonts are bundled unmodified and are not sold on their own.

## NuGet dependencies

Dependencies are restored from NuGet and keep their own licenses. The
`AvaloniaUI.DiagnosticsSupport` package is referenced for Debug builds only and
is excluded from Release output.

## NLog and NLog.Targets.AtomicFile

- Source: NLog (https://github.com/NLog/NLog), tag v6.2.2.
- Both packages are used by NurseScheduler and its CLI under BSD-3-Clause.

```text
Copyright (c) 2004-2024 Jaroslaw Kowalski <jaak@jkowalski.net>, Kim Christensen, Julian Verdurmen

All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions
are met:

* Redistributions of source code must retain the above copyright notice,
  this list of conditions and the following disclaimer.

* Redistributions in binary form must reproduce the above copyright notice,
  this list of conditions and the following disclaimer in the documentation
  and/or other materials provided with the distribution.

* Neither the name of Jaroslaw Kowalski nor the names of its
  contributors may be used to endorse or promote products derived from this
  software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE
LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR
CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF
SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS
INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN
CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE)
ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF
THE POSSIBILITY OF SUCH DAMAGE.
```

## Material.Avalonia (theme)

- Source: Material.Avalonia (https://github.com/AvaloniaCommunity/Material.Avalonia),
  tag v3.22.1.
- Copyright (c) CreateLab, SKProCH, appleneko2001 and Contributors.
- License: MIT.
- The package's `Material.Styles.dll` embeds the Roboto font, copyright 2011
  Google Inc., licensed under Apache-2.0
  (https://www.apache.org/licenses/LICENSE-2.0). The application overrides the
  theme font with Pretendard, so Roboto is shipped but not used for any UI text.

## Material.Icons.Avalonia (icons)

- Source: Material.Icons (https://github.com/SKProCH/Material.Icons).
- Copyright (c) 2021 SKProCH.
- License: MIT.
- The icon shapes are SVG path data taken from the Pictogrammers Material
  Design Icons (https://pictogrammers.com/library/mdi/) and compiled into the
  application. They are covered by the Pictogrammers Free License
  (https://github.com/Templarian/MaterialDesign/blob/master/LICENSE): the icons
  are Apache-2.0 (https://www.apache.org/licenses/LICENSE-2.0) or, for some
  icons, their respective licenses.

## Velopack installer and updater

- Source: Velopack, copyright Velopack Ltd.
  (https://github.com/velopack/velopack).
- License: MIT.
- The `Velopack` NuGet library is compiled into the application. The release
  packages also contain Velopack's prebuilt installer and updater programs
  (`Setup.exe`/`Update.exe` on Windows, `UpdateMac` on macOS, `UpdateNix` and
  the AppImage type2 runtime on Linux), added by the `vpk` packaging tool.
  Their own third-party notices ship with the `vpk` package
  (`vendor/THIRD_PARTY_NOTICES.md`).
- The Linux AppImage runtime (https://github.com/AppImage/type2-runtime, MIT)
  statically links libfuse (LGPL-2.1), squashfuse (BSD-2-Clause), zstd
  (BSD-3-Clause), zlib (zlib License) and musl libc (MIT). Their source code
  is available from https://github.com/libfuse/libfuse,
  https://github.com/vasi/squashfuse, https://github.com/facebook/zstd,
  https://zlib.net and https://musl.libc.org.


## Google OR-Tools and native dependencies

Release packages bundle the Google OR-Tools native solver library. By default
it is the official `Google.OrTools.runtime.*` package; with
`-p:OrToolsSatOnly=true` it is the CP-SAT-only `google-ortools-native` library
built by `native/ortools-sat/` from OR-Tools v9.15, into which OR-Tools and the
dependencies listed below are statically linked. Each component keeps its own
license.

| Component | Version | License |
|---|---|---|
| [Google OR-Tools](https://github.com/google/or-tools) (including the managed `Google.OrTools` package) | 9.15 | Apache-2.0 |
| [Abseil](https://github.com/abseil/abseil-cpp) | 20250814.1 | Apache-2.0 |
| [Protocol Buffers](https://github.com/protocolbuffers/protobuf) (native library and `Google.Protobuf`) | 33.1 | BSD-3-Clause |
| [utf8_range](https://github.com/protocolbuffers/protobuf/tree/main/third_party/utf8_range) (part of Protocol Buffers) | 33.1 | MIT |
| [RE2](https://github.com/google/re2) | 2025-08-12 | BSD-3-Clause |
| [zlib](https://zlib.net/) | 1.3.1 | zlib |
| [bzip2 / libbzip2](https://gitlab.com/bzip2/bzip2) | 1.1.0 (master) | bzip2 (BSD-style) |

Packages built with the official `Google.OrTools.runtime.*` package (the
default build, and `osx-x64` release packages) also contain the solvers that
package ships, under their own licenses: SCIP (Apache-2.0), HiGHS (MIT) and
COIN-OR CBC/CLP/CGL/OSI/CoinUtils (EPL-2.0). See the OR-Tools repository for
their notices.

The Apache-2.0 license text is in [LICENSE](LICENSE). The other license texts
follow.

### Protocol Buffers

```text
Copyright 2008 Google Inc.  All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

    * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
    * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
    * Neither the name of Google Inc. nor the names of its
contributors may be used to endorse or promote products derived from
this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

Code generated by the Protocol Buffer compiler is owned by the owner
of the input file used when generating it.  This code is not
standalone and requires a support library to be linked with it.  This
support library is itself covered by the above license.
```

### utf8_range

```text
MIT License

Copyright (c) 2019 Yibo Cai
Copyright 2022 Google LLC

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### RE2

```text
Copyright (c) 2009 The RE2 Authors. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * Neither the name of Google Inc. nor the names of its
contributors may be used to endorse or promote products derived from
this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

### zlib

```text
Copyright notice:

 (C) 1995-2022 Jean-loup Gailly and Mark Adler

  This software is provided 'as-is', without any express or implied
  warranty.  In no event will the authors be held liable for any damages
  arising from the use of this software.

  Permission is granted to anyone to use this software for any purpose,
  including commercial applications, and to alter it and redistribute it
  freely, subject to the following restrictions:

  1. The origin of this software must not be misrepresented; you must not
     claim that you wrote the original software. If you use this software
     in a product, an acknowledgment in the product documentation would be
     appreciated but is not required.
  2. Altered source versions must be plainly marked as such, and must not be
     misrepresented as being the original software.
  3. This notice may not be removed or altered from any source distribution.

  Jean-loup Gailly        Mark Adler
  jloup@gzip.org          madler@alumni.caltech.edu
```

### bzip2 / libbzip2

```text
This program, "bzip2", the associated library "libbzip2", and all
documentation, are copyright (C) 1996-2010 Julian R Seward.  All
rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions
are met:

1. Redistributions of source code must retain the above copyright
   notice, this list of conditions and the following disclaimer.

2. The origin of this software must not be misrepresented; you must
   not claim that you wrote the original software.  If you use this
   software in a product, an acknowledgment in the product
   documentation would be appreciated but is not required.

3. Altered source versions must be plainly marked as such, and must
   not be misrepresented as being the original software.

4. The name of the author may not be used to endorse or promote
   products derived from this software without specific prior written
   permission.

THIS SOFTWARE IS PROVIDED BY THE AUTHOR ``AS IS'' AND ANY EXPRESS
OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
ARE DISCLAIMED.  IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR ANY
DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE
GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS
INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY,
WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

Julian Seward, jseward@acm.org
bzip2/libbzip2 version 1.1.0 of 6 September 2010
```
