# Third-party notices

harvest-this is licensed under AGPL-3.0-or-later (see LICENSE). It is a Windows port of the
design of fauxx. Record every piece of code or data taken from another project below.

## Design reference

- **fauxx**: https://github.com/digital-grease/fauxx, AGPL-3.0. Architecture, module set,
  targeting engine and guardrails are modeled on it.

## Dependencies redistributed in release builds

- **Microsoft.Web.WebView2 SDK 1.0.4370.26** (NuGet `Microsoft.Web.WebView2`, including
  `WebView2Loader.dll` bundled in the exe). License text below. The WebView2 *runtime* is not
  redistributed: the app uses the copy installed on Windows, under Microsoft's own terms.

```
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors 
may not be used to endorse or promote products derived from this
software without specific prior written permission.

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

## Reused code and data

| What (path here) | Source (repo, path, commit) | License | Changes |
|---|---|---|---|
| _none yet_ | | | |
