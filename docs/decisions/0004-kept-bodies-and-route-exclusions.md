# httpserver ADR 0004 — A body kept for the handler, and a route that leaves out a middleware

- **Status:** **Accepted** by the owner, 2026-12-17 ("Accept all seven", with httpserver's five and sqlite's two),
  every question of §6 answered as recommended: (1) the body is kept in the context (`Body.load`), the exchange is not
  made rewindable; (2) names come from a new `useNamedIn`, `useIn` is unchanged; (3) a route cannot leave out the
  application's own middleware. Proposed the same day.
- **Scope:** `src/handler.cee` (`Context`, a new `Body`), `src/app.cee` (`App`, the middleware chain).

## 1. Context

1. **The body is read once.** It comes from the `Exchange`, which hands each byte out once. Laravel's
   `PreventRequestForgery` reads `_token` from a form or JSON body, and the handler then reads the same input. The
   port keeps the body in its own request type (`RequestInput.load(request, exchange)`), and every `web` handler
   reads its input from there, never from the exchange. `ctx.put("body", bytes)` would carry it too, but copies it
   into the scope's buffer, and nothing says where a handler should look, so a handler written against the exchange
   finds an empty body after a middleware read it.
2. **No exclusion per route.** A group's middleware run for each of its routes. Laravel for Rust's
   `.without_middleware::<PreventRequestForgery>()` takes one out for one route (a webhook in the `web` group). The
   port offers `PreventRequestForgery.create().except([...])` with paths instead. A sibling group without the
   middleware works today, but must be given new instances of every other middleware of the group, which then do not
   share their state (a rate limit's table, a session store's cache).

## 2. Decision

### 2.1 A body kept in the context

```ceesafe
/// The request's whole body, read from the exchange once and kept for what runs after.
public struct Body {
    /// Reads the body (`exchange.readToEnd`) into the context the first time; does nothing after. `Status(413)` past
    /// `limit` bytes (with `Content-Length` larger than `limit`, before reading any); `Internal` if out of memory, the
    /// request's budget included.
    public async fn load<S: Send + Share>(
        ctx: borrow mut Context<S>,
        exchange: borrow mut Exchange,
        limit: usize,
    ) -> Result<void, HandlerError>
}

// On Context:
/// The body `Body.load` read, or null if none did.
public fn body(borrow this) -> Slice<u8>?
/// Keeps `bytes` as the body, for a middleware that read it its own way (a decompressor). Replaces what was kept.
public fn keepBody(borrow mut this, bytes: Vector<u8>)
```

- The bytes are moved into the context, not copied; the context owns them until the request ends.
- A middleware and a handler that both call `Body.load` then `ctx.body()` see the same bytes, whichever runs first.
  `Form.value(body, …)` and `Multipart.of(body, …)` take them as they are. `Upload`, which streams from the exchange,
  cannot run after a `load`; its documentation says so.
- The `Exchange` is untouched: after `load`, `exchange.read` returns 0. The handler documentation says to read a
  body with `Body.load` when middleware may have read it.

### 2.2 Leaving out a middleware for one route

```ceesafe
/// Names a middleware added with `useIn`, so a route can leave it out.
public struct MiddlewareId { private entry: u32; }

/// `useIn`, returning the middleware's name.
public fn useNamedIn(
    borrow mut this,
    group: u32,
    m: Box<dyn Middleware<S> + Send + Share>,
) -> Result<MiddlewareId, RouteError>

/// `routeIn` for a route that does not run the middleware in `without`. A name that the group's chain does not have
/// is `NoSuchMiddleware` (a new `RouteError` variant); one of the application's (group 0) is `NoSuchMiddleware`
/// too: they run for every request, routed or not, as Laravel's global middleware do.
public fn routeWithout(
    borrow mut this,
    group: u32,
    method: Method,
    pattern: StringView,
    without: Slice<MiddlewareId>,
    handler: Box<dyn Handler<S> + Send + Share>,
) -> Result<void, RouteError>
```

- `use` and `useIn` are unchanged (their result stays `void`), so no caller changes.
- The router keeps, beside `groupOf`, the routes' left-out entries in a side table that only routes with exclusions
  have; `App.before` skips those entries of the group's chain. A route without exclusions costs one comparison per
  request.
- If ADR 0001 is accepted, `fallbackIn` gets the same `without` form (`fallbackWithout`).

## 3. Alternatives

- **`ctx.put` for the body** (works today): a copy into the scope's buffer, and no convention; `Body` is the
  convention with no copy.
- **Rewind the exchange** (keep what was read in `Exchange` and serve it again from `read`): the natural place, but
  CeeSafe.Web's `Exchange` hands the body out of the connection's buffers, which the next read reuses, and keeping
  every body would cost each request what only some need, in another repository's API. Not proposed.
- **Exclude by type** (`without::<PreventRequestForgery>()`): CeeSafe has no type identity at run time for a
  `Box<dyn Middleware<S>>`; a name returned when it is added is the exact equivalent.
- **Exclude by a name string** (`Middleware.name()`): every middleware would gain a method, and two instances of one
  type could not be told apart.
- **Sibling groups** (works today): duplicated instances and state (§1.2).
- **Paths in the middleware** (`except([...])`, the port's): every middleware writes it again, and it is a second
  route table that can drift from the first.

## 4. Consequences

- The port replaces `RequestInput.load` with `Body.load` and `ctx.body()`, and `except([...])` with
  `routeWithout(web, Method.Post, "/webhook", [csrf], handler)`.
- Size: §2.1 about 60 lines and 80 of tests; §2.2 about 90 and 100.

## 5. Testing

- A middleware that loads a 10 kB form body and reads a field, then a handler that loads again and reads another
  field; a handler with no middleware; `limit` with and without `Content-Length` (413); a budget too small (500).
- `routeWithout` leaving out the second of three group middleware (a counter in each); a sibling route of the same
  group runs all three; a name from another group, and one of group 0's, refused; an exclusion in a nested group.

## 6. Questions for the owner

1. **`Body.load` with the body kept in the context, rather than a rewindable exchange?** Recommended: yes; the
   exchange stays CeeSafe.Web's and frees as it reads.
2. **Names returned by a new `useNamedIn`, rather than a changed `useIn`?** Recommended: yes; `useIn`'s callers do
   not change.
3. **May a route leave out the application's own (group 0) middleware?** Recommended: no, as in Laravel; they run for
   unrouted requests too, and their `after` runs for every response.

## 7. As built (2026-12-17)

- `src/handler.cee`: `Body.load` (it reserves the declared length, then reads in 4 KiB pieces; 413 by the declared
  length before reading, or once the bytes read pass `limit`), `Context.body` and `Context.keepBody`; the context owns
  the bytes.
- `src/app.cee`: `MiddlewareId`, `useNamedIn`, `routeWithout`, and `RouteError.NoSuchMiddleware` in
  `src/route.cee`. The left-out entries are kept by route index (`skipOf`, `skipSets`), which a route added with
  `route` or `routeIn` does not grow; `before` skips them in the group's chain.
- `fallbackWithout` comes with decision 0001's fallbacks.
- Tests in `tests/kept.cee`: `aBodyReadByMiddlewareIsKeptForTheHandler` (a form read by a middleware and the
  handler, by length and chunked; a handler alone; a kept body; 413 both ways) and
  `aRouteLeavesOutMiddlewareOfItsGroup` (one left out, two across a nested group, none, and the four refusals).
