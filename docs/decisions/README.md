# httpserver's design decisions

A change to httpserver's public API, or to what its documented behaviour means, is written here first, in the manner
of CeeSafe's ADRs and CeeSafe.Web's Web ADRs: its context, the decision with exact signatures, the alternatives, the
consequences, how it is tested, and the questions the owner settles. It is implemented once the owner accepts it;
its status line then says when and how.

| # | Decision | Status |
|---|---|---|
| [0001](0001-unrouted-and-error-replies.md) | Fallback routes, an error hook for the replies httpserver makes itself, and error replies that keep the fields already set | Proposed |
| [0002](0002-cron-days-and-extensions.md) | Cron: which rule joins the two day fields, and `L`, `W` and `#` | Proposed |
| [0003](0003-civil-time-and-zones.md) | Civil time in public, and zones given by rules (named zones from a time zone database) | Proposed |
| [0004](0004-kept-bodies-and-route-exclusions.md) | A body read by middleware kept for the handler, and a route that leaves out one of its group's middleware | Proposed |
| [0005](0005-vite-manifest-and-names.md) | Laravel-style tags from a Vite manifest, and the names `Router` and `Health` | Proposed |

The first five were asked for by the port of Laravel for Rust to CeeSafe (its `CEESAFE_GAPS.md`, section
"httpserver").
