# httpserver ADR 0005 — Tags from a Vite manifest, and the names `Router` and `Health`

- **Status:** **Accepted** by the owner, 2026-12-17 ("Accept all seven", with httpserver's five and sqlite's two),
  every question of §6 answered as recommended: (1) the port's `Vite` moves into `httpserver_vite` as `ViteAssets`,
  asynchronous and with a cache for production; (2) the manifest is read with CeeSafeLibs' `json`; (3) `Router` and
  `Health` are not renamed. Proposed the same day.
- **Scope:** `vite/` (`httpserver_vite`, a new file); `src/route.cee` and `src/ratelimit.cee` only if question 3 is
  answered otherwise than recommended.

## 1. Context

1. `httpserver_vite` serves a single-page application: Vite's dev server behind a proxy, or the built files, with the
   application's own `index.html` naming its assets. A server-rendered page (Laravel's Blade `@vite(...)`, Inertia's
   root view, CosmoApiServer's `ViteFrontendMiddleware`) writes the tags itself, from the build's
   `.vite/manifest.json` (or, while `vite` runs, from the dev server's URL in a "hot" file). README's "What is not
   here yet" leaves this out on purpose. The port carries Laravel for Rust's `laravel-vite-rust` crate as `Vite`
   (`src/vite.cee`, 401 lines over CeeSafeLibs' `json`): `tags(entries)` (stylesheets, `modulepreload` for imported
   chunks, then scripts, with a CSP nonce and integrity), `reactRefresh()`, and `manifestHash()` for Inertia's asset
   version.
2. `httpserver.Router` and `httpserver.Health` are public types whose names Laravel's port also uses (`Router` for
   its route registrar, `Health` for its health route). A file that imports both packages whole (`import httpserver;
   import laravel;`) has two of each; the port imports httpserver's names one by one (`import httpserver.App;`), and
   CeeSafe's qualified names (`httpserver.Router`) and ADR 0364's re-exports settle any one use.

## 2. Decision

### 2.1 `ViteManifest` in `httpserver_vite`

The port's `Vite`, generalised and made asynchronous, in `vite/src/manifest.cee`:

```ceesafe
/// Where a server-rendered page's Vite assets come from.
public struct ViteAssets {
    /// The public directory (`public`): the build under `build/`, the hot file at `hot`, as `laravel-vite-plugin`
    /// writes them.
    public fn inPublic(publicDir: StringView) -> Result<ViteAssets, AllocError>
    /// The build directory under the public one (`build`).
    public fn buildDirectory(this, dir: StringView) -> Result<ViteAssets, AllocError>
    /// The hot file's path.
    public fn hotFile(this, path: StringView) -> Result<ViteAssets, AllocError>
    /// A CSP nonce on every tag; empty for none.
    public fn nonce(this, nonce: StringView) -> Result<ViteAssets, AllocError>
    /// Read the manifest once and keep it (production), rather than on every call (development; the default).
    public fn cached(this, on: bool) -> ViteAssets

    /// The tags for `entries` (`resources/js/app.ts`), one per line, appended to `out`: from the dev server while the
    /// hot file names it, else from the manifest (stylesheets, then `modulepreload` for imported chunks, then
    /// scripts, each once, with `integrity` where the manifest has it). Without a manifest, an HTML comment says so.
    public async fn tags(borrow this, entries: Slice<StringView>, out: borrow mut Vector<u8>) -> Result<void, ViteError>
    /// React's refresh preamble while the dev server runs; nothing otherwise.
    public async fn reactRefresh(borrow this, out: borrow mut Vector<u8>) -> Result<void, ViteError>
    /// The URL of one built asset (`asset('resources/images/logo.png')`): the dev server's or the manifest's file.
    public async fn asset(borrow this, entry: StringView, out: borrow mut Vector<u8>) -> Result<void, ViteError>
    /// A hash of the manifest's bytes (FNV-1a, 16 hex digits), for an asset version; null without a manifest.
    public async fn version(borrow this, out: borrow mut Vector<u8>) -> Result<bool, ViteError>
}

public enum ViteError { OutOfMemory, BadManifest, Io(IoError) }
```

- Files are read with `AsyncFiles`, not blocking calls: the helper runs inside handlers on the event loop.
- `httpserver_vite` gains a dependency on CeeSafeLibs' `json` for the manifest.
- CosmoApiServer's `ViteFrontendMiddleware` (the page written from the manifest) can be built on it later; not part
  of this decision.

### 2.2 The names stay

`Router` and `Health` are not renamed. The clash appears only where a file imports both packages whole, and the
language has two answers already: one-by-one imports, and qualified names. A rename would break every program that
names them to spare one that can choose its imports. The README's "Using it in a program" gains a sentence: import
httpserver's names one by one beside a framework that has its own `Router`.

## 3. Alternatives

- **Leave the helper in the port.** It works there; but it is not Laravel's alone (any server-rendered page with
  Vite needs it, as CosmoApiServer's middleware shows), and `httpserver_vite` is where a CeeSafe user looks for it.
- **Write the manifest reader without `json`** (a small reader of the manifest's shape): one dependency fewer, a
  second JSON reader to keep. Question 2.
- **Rename** `Router` to `RouteTable` and `Health` to `HealthAnswer`, keeping the old names one release: there are
  no type aliases in CeeSafe, so "keeping" means two types; and the clash is the port's to avoid at no cost.

## 4. Consequences

- The port's `src/vite.cee` goes; its root view calls `assets.tags(...)`, and Inertia's version is
  `assets.version(...)`.
- Size: about 350 lines and 200 of tests (manifests from `vite build` and `laravel-vite-plugin`, a hot file).

## 5. Testing

In `vite/tests/`: the tags for an entry with CSS, an imported chunk and a dynamic import (not preloaded), with and
without a nonce and integrity; two entries sharing a chunk (each tag once); a hot file (the dev server's tags and
React's preamble); no manifest (the comment); a malformed manifest (`BadManifest`); `cached(true)` reading once
(the file changed between calls); compared against what Laravel for Rust's `laravel-vite-rust` writes for the same
manifest (the port's tests have such cases).

## 6. Questions for the owner

1. **Move the port's `Vite` into `httpserver_vite` as `ViteAssets`?** Recommended: yes, asynchronous and with a cache
   for production.
2. **Read the manifest with CeeSafeLibs' `json`?** Recommended: yes.
3. **Rename `Router` or `Health`?** Recommended: no; document importing httpserver's names one by one.

## 7. As built (2026-12-17)

- `vite/src/manifest.cee`: `ViteAssets` (`inPublic`, `buildDirectory`, `hotFile`, `nonce`, `tags`, `reactRefresh`,
  `asset`, `version`) and `ViteError`; `httpserver_vite` depends on CeeSafeLibs' `json` at `ca0a13f`, the revision
  `auth/` and `bench/` pin. Three departures from §2.1, each smaller than what it replaces:
  - `cached(this, on: bool)` is `preload(this) -> Result<ViteAssets, ViteError>` (async): it reads the manifest
    once, when the program starts, so a handler never shares a cache it would have to lock;
  - `asset` answers `Result<bool, ViteError>`, false for a manifest without the entry (Laravel throws);
  - `ViteError` has `Cancelled`, for a request's task cancelled while a file is read.
- The README's "Using it in a program" says to import httpserver's names one by one beside a framework with its own
  `Router` (§2.2).
- Test in `vite/tests/manifest.cee`, `viteAssetsFromAManifestAndTheDevServer`: no manifest; the plugin's manifest;
  Vite's own, which wins, with two entries sharing a chunk, a dynamic import (not preloaded), a stylesheet entry,
  integrity and a nonce; the version (FNV-1a, worked out in Python); an asset; another build directory and escaped
  attributes; `preload` not seeing a later build; `BadManifest`; the hot file's tags, asset and React preamble.
