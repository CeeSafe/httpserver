# httpserver ADR 0001 — Fallback routes, an error hook, and error replies that keep their fields

- **Status:** **Accepted** by the owner, 2026-12-17 ("Accept all seven", with httpserver's five and sqlite's two),
  every question of §6 answered as recommended: (1) a fallback takes GET and HEAD only; (2) `restart` drops the
  representation fields and `cache-control`/`expires`; (3) a timeout's 504 goes through the hook, under a second bound
  of the same length; (4) one hook per application; (5) CeeSafe.Web is asked for `Exchange.restart`. Proposed the same
  day. Implemented in full (§7): §2.1, §2.2 and §2.4 first, then §2.3 once CeeSafe.Web's Web ADR 0034 (accepted and
  implemented 2026-12-17) gave `Exchange.restart`. **To move:** the CeeSafe.Web pin, 5cd6ead on CeeSafe.Web's branch
  `claude/laravel-gaps`, not yet merged; it moves to CeeSafe.Web's main once that branch is merged.
- **Scope:** `src/app.cee` (`App`), `src/handler.cee` (a new interface), `static/src/files.cee` (`Files`),
  `vite/src/frontend.cee` (its reserved-prefix 404). CeeSafe.Web's `web_http` `Exchange` (one method, its own Web ADR).

## 1. Context

What httpserver answers when no handler does is fixed today, and an application cannot change it:

1. **No route for the path.** `App.unrouted` sends 404 with an empty body. There is no fallback: a `{*rest}` route
   is per method, so `GET /{*path}` makes every unrouted `POST` a 405 where 404 is right, and it runs the catch-all's
   group's middleware for paths under another group's prefix (`/api/x` with no API route there). The Laravel port mounts `Files` at `GET /{*path}` behind a wrapper (`PublicFiles`, in the port's
   `error_page.cee`) that stats the file first, because `Files` answers a missing one with its own empty 404.
   `httpserver_vite`'s `Frontend.mount` has the same shape (`/{*path}`, for GET when built and six methods in
   development, and a reserved-prefix check).
2. **A path with routes, none for the method.** 405 with `Allow` (the path's methods and OPTIONS), empty body. Laravel
   for Rust renders it as its error page with `Allow: GET, HEAD, POST`; the port cannot, and it is the one answer of
   its differential test (`differential/posts/compare.py`) that differs.
3. **A handler or middleware that fails.** `Err(HandlerError.Status(s))` or `Err(Internal)` returned before the head
   left goes back to the driver, which calls `Exchange.respondError`: status `s` (or 500), no content, and
   `this.response.reset()` first, so every field set so far is dropped, `Set-Cookie` and `Vary` included. The port
   renders its error page in `WebRoute` for its routes' handlers, and adds its cookies there (`SaveWebRequest`); a
   failure in a middleware still gets the driver's reply, without the session's cookie.
4. **The application's `after`** runs for responses that go through `Exchange.send`/`write` (`beforeHead`), so
   `Cors`, `SecurityHeaders` and `alt-svc` are on httpserver's own 404 and 405, but not on `respondError`'s replies,
   which the encoder writes directly.

Laravel for Rust: a fallback (`route.fallback(handler)`) takes GET and HEAD for any path no route and no file in
`public/` matches, under its group's prefix, longest prefix first; other methods get a 404 without the fallback's
middleware (so a form posted to a missing page is not refused for its CSRF token). Errors become the error page,
through the middleware that wrap the route, so a session's cookie is on it.

## 2. Decision

### 2.1 Fallback handlers

```ceesafe
/// Handles the GET and HEAD requests (HEAD through GET, as for routes) whose path no route has, behind the
/// application's middleware. `fallbackIn` with group 0.
public fn fallback(borrow mut this, handler: Box<dyn Handler<S> + Send + Share>) -> Result<void, RouteError>

/// `fallback` for the paths under `group`'s prefix (the prefix itself included), behind `group`'s middleware, with
/// its timeout and budget. The fallback of the longest prefix that holds the path wins; a second fallback for one
/// group replaces the first. `NoSuchGroup` for a group that does not exist.
public fn fallbackIn(borrow mut this, group: u32, handler: Box<dyn Handler<S> + Send + Share>) -> Result<void, RouteError>
```

- Order: a route for the method; else, if the path has routes, 405 (§2.2); else, for GET and HEAD, the fallback
  whose prefix holds the path; else 404 (§2.2). A fallback never turns another method's 404 into a 405, and its
  group's middleware do not run for that 404.
- A prefix holds a path when the path is the prefix or continues it with `/` (`/api` holds `/api` and `/api/x`, not
  `/apix`). Group 0's empty prefix holds every path.
- The handler has no route parameters; it reads `request.path()`. `Files` looks up the whole path when it has no
  `path` parameter, as it does today on a single-path route.
- Kept in the router as routes are (an index into its handlers and `groupOf`), so `dispatch` and the access log treat
  it as a route: `RouteMatch` gains no variant; `App` asks its fallbacks after `Router.find` answers `NotFound`.

### 2.2 An error hook

```ceesafe
/// Why httpserver answers a request with an error of its own.
public enum ErrorCause {
    /// No route has the path, and no fallback took it: 404.
    NotFound,
    /// The path has routes, none for the method: 405. The methods it has, over `Methods.index`, with OPTIONS, which
    /// httpserver answers for it.
    MethodNotAllowed(u32),
    /// A middleware or the handler returned `Err(HandlerError.Status(status))` before the head was sent.
    Status,
    /// A middleware or the handler returned `Err(HandlerError.Internal)` before the head was sent: 500.
    Internal,
    /// The request's time (`timeout`, `timeoutIn`) was up before the head was sent: 504.
    TimedOut,
}

/// Renders the errors httpserver answers itself: a page, a JSON problem, a template.
public interface ErrorPages<S: Send + Share> {
    /// Answers the request with `status` for `cause`, through `exchange` as a handler does. `ctx` is the request's,
    /// with what its middleware left (a session, a user). For `MethodNotAllowed` the reply must carry `Allow`
    /// (RFC 9110 §15.5.6): `allowValue` writes httpserver's. An error, or a reply that sends no head, leaves the
    /// request to httpserver's plain reply (§2.3).
    async fn render(
        borrow this,
        ctx: borrow mut Context<S>,
        request: borrow Request,
        exchange: borrow mut Exchange,
        status: StatusCode,
        cause: ErrorCause,
    ) -> Result<void, HandlerError>;
}

/// Renders httpserver's own errors with `pages` from now on (§2.2's rules). One per application; a second replaces it.
public fn errorPages(borrow mut this, pages: Box<dyn ErrorPages<S> + Send + Share>)

/// The methods in `mask` (over `Methods.index`) as an `Allow` value, `GET, HEAD, OPTIONS`, appended to `out`.
public fn allowValue(mask: u32, out: borrow mut Vector<u8>) -> Result<void, AllocError>
```

- **When.** For the causes above, while no byte of the head has been sent. Not for `HandlerError.Io` (the connection
  failed), not for a trap (`isolateRequests`, HTTP/2 and HTTP/3 streams: the request's state is gone, and the driver
  answers 500 as today), not for `OPTIONS` (204 is not an error), not when a middleware answered (`Flow.Responded`).
- **Which middleware have run.** For `NotFound` and `MethodNotAllowed`, the application's (group 0), as today; for a
  route's failure, those of its chain up to the one that failed. The hook runs after them, in the same context.
- **Bounds.** Under the request's budget, and under its timeout again (a fresh `timeoutOf(group)`), so a slow page
  cannot hold the request past twice its bound; `TimedOut`'s page runs under the same rule.
- **No recursion.** If `render` fails or sends no head, httpserver sends its plain reply for the status (§2.3); the
  hook is not called a second time for the same request.
- **Without a hook** everything is answered as today, but through §2.3: empty body, `Allow` for 405, the status the
  error asked for, and the fields kept.
- The access log records the status that was sent.

### 2.3 Error replies keep the fields already set

httpserver answers its own errors through the exchange, not by returning them to the driver: on
`Err(Status(s))`, `Err(Internal)` or the timeout's 504, with the head not sent, `App.handle` calls
`exchange.restart()` (§2.3.1), then the hook or `exchange.send(status, "")`, and returns `Ok()`. So:

- fields set before the failure stay, but for the ones that describe the content that is no longer sent:
  `Set-Cookie`, `Vary`, `WWW-Authenticate`, `Retry-After`, CORS's and the security headers stay; `content-type`,
  `content-length`, `content-encoding`, `content-language`, `content-location`, `content-range`, `etag`,
  `last-modified`, and `cache-control` and `expires` go (§4, question 2);
- the application's `after` runs for error replies, as it does for the 404 and 405 today;
- a body that was written but not sent (it waited in the buffer) is dropped, as `respondError` drops it today.

If `restart` answers false (the head left meanwhile, as it can when the buffer filled), the error goes back to the
driver as today, which closes the connection.

#### 2.3.1 What CeeSafe.Web is asked for

One method on `web_http`'s `Exchange`, in a Web ADR of its own:

```ceesafe
/// Drops what an unsent response holds so it can be started again: the body bytes buffered or gathered, a declared
/// length, its trailers, and its representation fields (`content-type`, `content-length`, `content-encoding`,
/// `content-language`, `content-location`, `content-range`, `etag`, `last-modified`, `cache-control`, `expires`).
/// The status goes back to 200; the other fields stay. False, and nothing changed, once the head was sent.
public fn restart(borrow mut this) -> bool
```

`respondError` is unchanged: it stays the driver's last resort, a clean slate, for a trap and for a reply httpserver
could not make.

### 2.4 Files and the frontend leave their 404 to the application

```ceesafe
/// What `handle` does, but for a path that names nothing to serve (no file, no index, no fallback page): false,
/// with nothing sent, so the caller can answer otherwise. A refused path is nothing to serve too.
public async fn serve(
    borrow this,
    ctx: borrow mut Context<S>,
    request: borrow Request,
    exchange: borrow mut Exchange,
) -> Result<bool, HandlerError>
```

`Files.handle` returns `Err(HandlerError.Status(404))` where it sends an empty 404 today, so the application's hook
renders it; without a hook the reply is the same bytes as today. `Frontend`'s reserved-prefix 404 does the same.
(`Files`' own 405 for another method stays as it is; as a fallback it sees GET and HEAD only.)

The port's fallback is then `files.serve(...)` and, when that is false, `Err(HandlerError.Status(404))`; its
`PublicFiles` and its stat go.

## 3. Alternatives

- **A `{*rest}` route** (today's workaround): for GET alone, a POST to an unknown path is 405; for every method, its
  group's middleware run for every method; either way one group's catch-all takes the unrouted paths of every other
  group. Rejected.
- **A fallback for every method.** Simpler, and a handler can answer 404 itself; but its group's middleware then run
  for the POST (the port's CSRF check refuses it with 419 before the handler can say 404). Laravel's, Laravel for
  Rust's and a file server's fallback is GET and HEAD. Question 1.
- **Hooks per status** (`app.notFound(handler)`, `app.methodNotAllowed(handler)`): three registrations for one page
  that differs only by its status; a single hook with a cause reads better and is what both Laravel and ASP.NET Core
  (`UseStatusCodePages`, `UseExceptionHandler`) converge on.
- **Leave errors to the driver and change `respondError` to keep fields** (the gap's literal fix, in CeeSafe.Web
  alone): fixes the cookies, but not the body (no page), not `after`, and it changes what every driver does after a
  trap, where keeping fields is not clearly right. `restart` is narrower and used only where the application chose to
  answer.
- **Do it in httpserver without CeeSafe.Web.** Not possible: httpserver cannot see whether body bytes wait in the
  buffer, nor remove a field, and `send` after a partial `write` would frame the old bytes with the new length.
- **A per-group hook** (`errorPagesIn(group, …)`, the API group answering JSON): left out; the hook sees
  `request.path()` and the context (the port keys its JSON on the route's group, which it can `put` in middleware).
  Question 4.

## 4. Consequences

- The port drops `PublicFiles`' stat, `WebRoute`'s own error rendering and part of `SaveWebRequest`; its 405 is its
  error page with the `Allow` it wants; a failed middleware's reply carries the session's cookie.
- `Frontend.mount` can use `fallback` (GET and HEAD) for built files; in development it proxies every method, so it
  keeps its `/{*path}` routes. A separate change, not part of this decision.
- Behaviour that changes without a hook: an error reply keeps the non-representation fields set before it, and runs
  the application's `after`. An application that set a field meaning "success" and then failed would now send it on
  the error; none of httpserver's own middleware does.
- Cost: nothing on the path of a request that succeeds; one prefix scan over the fallbacks (one or two) on a 404.
- Size: httpserver about 250 lines and 250 of tests; CeeSafe.Web about 60 and its tests.

## 5. Testing

In `tests/app.cee` (and `static/tests/files.cee`), over the mock connection as today:

- a fallback for GET and HEAD at `/` and one under `/api`: longest prefix wins; `/apix` is the root's; POST to an
  unknown path is 404 without the fallback group's middleware (a middleware that counts its calls); a path with a
  POST route answers GET with 405, not the fallback;
- the hook for each cause: the status, the cause, `Allow` from `allowValue`, the context's values from middleware;
- a hook that fails, and one that sends nothing: the plain reply, the hook called once;
- a handler that sets `set-cookie`, `vary`, `content-type` and `etag`, writes 10 bytes, and fails: the reply keeps
  the first two, has neither of the others nor the 10 bytes, and has the application's `after` fields;
- a handler that wrote past the buffer before failing: the connection closes, as today;
- the timeout's 504 through the hook; `isolateRequests` with a trap: the driver's 500, no hook;
- `Files.serve` false for a missing file, a refused path and a directory without an index; `Files.handle`'s 404
  unchanged on the wire without a hook.

## 6. Questions for the owner

1. **A fallback for GET and HEAD only, or for every method?** Recommended: GET and HEAD, as Laravel and a file server
   do; another method on an unrouted path is 404 without the fallback's middleware.
2. **Which fields does `restart` drop?** Recommended: the representation fields and `cache-control`/`expires` (an
   error must not be cached by a `max-age` meant for the content), and keep the rest.
3. **Is the 504 of a timeout an error the hook renders?** Recommended: yes, under a second bound of the same length.
4. **One hook per application, or one per group as well?** Recommended: one per application now; a group's can come
   later without changing this one.
5. **Ask CeeSafe.Web for `Exchange.restart` (§2.3.1)?** Recommended: yes, as a Web ADR, before this is implemented;
   httpserver's manifest then pins the revision that has it.

## 7. As built (2026-12-17)

§2.1, §2.2 and §2.4 came first, without §2.3; §2.3 followed the same day, on CeeSafe.Web's `Exchange.restart` (Web
ADR 0034, as §2.3.1 asked, also with `ResponseHead.removeNamed` public).

- **CeeSafe.Web's pin.** Every manifest of this repository names CeeSafe.Web at 5cd6ead, the head of its branch
  `claude/laravel-gaps` (Web ADRs 0033 and 0034), which is not merged yet. Once it is, the pins move to the merge on
  CeeSafe.Web's main, and `ceesafec fetch` rewrites the locks.
- **§2.3.** `App.answered` takes a route's `Err(Status(s))`, `Err(Internal)` and the timeout's 504 while no head was
  sent: `restart`, then the error pages, or the plain reply (`send(status, "")`) without pages or when they fail. The
  application's `after` runs for it, `Set-Cookie`, `Vary` and the other fields stay, and what the handler wrote and
  the representation fields are gone. If `restart` answers false (the head had left), the error goes back to the
  driver, which closes the connection, as before.
- **The interim limits are gone.** Without pages, `Files`' and `Frontend`'s 404 keep the fields and run `after`. A
  page for a failed handler no longer closes its connection, and a handler that had begun its body (still
  buffered) gets the whole page in place of it (`/started`).
- **One departure, a refinement of §2.3:** an `Internal` (500) still closes its connection after the reply, page or
  plain, as the driver's own `respondError(500, close)` does: a handler that failed that way may have left the
  request in a state the connection should not carry on from. `Status` and `TimedOut` keep the connection.
- **Not tested here:** HTTP/2 and HTTP/3. `restart` is the exchange's own and is tested over HTTP/1.1 and HTTP/2 in
  CeeSafe.Web; httpserver's tests run over HTTP/1.1.

As built:

- `src/handler.cee`: `ErrorCause` and `ErrorPages<S>`. The status is set before `render`, so a page that returns `Ok`
  without sending leaves that status with no content (and the fields); a page that fails is dropped with a second
  `restart`, and httpserver's plain reply follows.
- `src/app.cee`: `fallback`, `fallbackIn`, `fallbackWithout` (decision 0004's form; a second fallback for a group
  replaces the first, and its exclusions), `errorPages`, `allowValue`. A fallback is a route of its group that no path
  leads to (`Router.addUnrouted`), found after `Router.find` answers `NotFound` for GET or HEAD, so its group's
  middleware, timeout, budget and access log apply as to a route. The timeout's 504 is told from a handler's own
  504 by the time it took. The page runs under the request's budget, and once more under its timeout.
- `static/src/files.cee`: `Files.serve`; `handle` is `serve`, then `Err(Status(404))`. `vite/src/frontend.cee`: the
  reserved prefixes' 404 is `Err(Status(404))`.
- Tests: `tests/errors.cee` (`fallbacksTakeWhatNoRouteHas`, `errorPagesAnswerWhatHttpserverAnswers`,
  `errorPagesThatFailLeaveThePlainReply`, `errorRepliesKeepTheirFields`: the fields that stay and go, the next
  request on the same connection, a 500's close, a flushed head) and `static/tests/files.cee` (`Files.handle`'s 404
  through the pages and, without them, with `SecurityHeaders`' fields and the next request; `serve` as a fallback;
  another method's 404).
