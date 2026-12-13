# TodoMVC: Vue, Speedometer's production build

The `dist` folder of Speedometer's `suites/todomvc/architecture-examples/vue` at commit
a9ba16a2e6536c0d0aa44d3af271154d96ba12d0 (https://github.com/WebKit/Speedometer), its source maps left out and its `js` and `css` folders flattened into this one. A test
fixture, never shipped. Its parts:

- The app and its sheet: TodoMVC (MIT, Addy Osmani, Sindre Sorhus, Pascal Hartig, Stephen Sawchuk), as Speedometer's
  workload.
- `chunk-vendors.*.js`: Vue 3.2.47 (MIT, Yuxi (Evan) You) and core-js (MIT, Denis Pushkarev), bundled by webpack (MIT).
- Speedometer's own changes: BSD 2-Clause, below.

```
Copyright (C) 2013-2024 Apple Inc. All rights reserved.
Copyright (C) 2017-2024 Google Inc. All rights reserved.
Copyright (C) 2022-2024 Mozilla Corporation. All rights reserved.
Copyright (C) 2023-2024 Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions
are met:
1.  Redistributions of source code must retain the above copyright
    notice, this list of conditions and the following disclaimer.
2.  Redistributions in binary form must reproduce the above copyright
    notice, this list of conditions and the following disclaimer in the
    documentation and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY APPLE INC. AND ITS CONTRIBUTORS ``AS IS'' AND ANY
EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL APPLE INC. OR ITS CONTRIBUTORS BE LIABLE FOR ANY
DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON
ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

The MIT licence of TodoMVC, Vue and core-js is the one in `../todomvc-es5/LICENSE.md`, with their own copyright lines
above.
