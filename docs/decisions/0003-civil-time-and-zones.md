# httpserver ADR 0003 — Civil time and zones: take lib/std's, and a zone per job

- **Status:** **Accepted** by the owner, 2026-12-17 ("Accept all seven", with httpserver's five and sqlite's two),
  every question of §6 answered as recommended: (1) wait for CeeSafe's ADR 0390 and take lib/std's `TimeZone` and
  lib/core's civil types (§2.1), §2.2 only if 0390 were declined; (2) a zone per job (`Scheduler.cronIn`); (3)
  httpserver does not depend on a tz database. Proposed the same day. Implemented the same day by §2.1 (§7), on
  CeeSafe's ADR 0390 as built on CeeSafe's branch `claude/laravel-gaps-std-adrs`. **Needs a compiler with ADR 0390:**
  no release has it yet, and 0.95.102 does not compile httpserver from this change on. The manifests' `ceesafec =
  ">=0.95.59"` (`>=0.95.77` for `auth/`) stays until then, since the branch's compiler also calls itself 0.95.102; on
  the release with ADR 0390 every manifest whose package uses httpserver's `src` becomes `>=` that release.
- **Scope:** `src/schedule.cee` (`Zone`, `Cron`, `Scheduler`, the private `civil` and `offsetAt`).

## 1. Context

- `Cron` turns an instant into the fields it reads with a private `civil(local)` (Hinnant's days-to-civil, without
  the year) and a private `offsetAt(zone, t)`. The port needs the same for `schedule:list`'s dates and a task's time
  window, and has written them again (`CivilTime`, `civilOf`, `daysFromCivil`, `isLeapYear`, `daysInMonth`,
  `offsetOf` in its `schedule.cee`).
- `Zone` is `Utc`, `Local` (the system's zone, through `Clock.localOffset`) or `Fixed(seconds)`. Laravel's
  `timezone('America/New_York')` becomes `Zone.Fixed(...)` in the port, wrong half the year. One `Scheduler` has one
  zone for every job; Laravel's zone is per task.
- Two proposals elsewhere cover the same ground. CeeSafe's ADR 0390 adds civil types to lib/core (`Date`,
  `TimeOfDay`, `DateTime`, `OffsetDateTime`, `Weekday`) and, to lib/std, an interface
  `TimeZone { fn offsetAt(borrow this, at: UnixTime) -> i32; fn resolve(borrow this, local: DateTime) -> OffsetDateTime?; }`
  with `FixedZone` and `SystemZone`; its §2.6 says httpserver's `Cron` can take a `TimeZone` and drop its civil code.
  CeeSafeLibs' ADR 0407 adds the IANA database (`time.TimeZone.named("America/New_York")`). A third public
  civil-time API, in httpserver, would be one too many.

## 2. Decision

### 2.1 With ADR 0390 accepted (recommended path)

httpserver publishes no civil-time helpers of its own; programs use lib/core's `Date` and `DateTime`. `Cron` reads
lib/std's `TimeZone`:

```ceesafe
impl TimeZone for Zone   // Utc and Fixed(s): s; Local: Clock.localOffset

/// `due` on `zone`'s clock.
public fn dueIn<Z: TimeZone>(borrow this, at: i64, zone: borrow Z) -> bool             // on Cron
/// `next` on `zone`'s clock.
public fn nextIn<Z: TimeZone>(borrow this, after: i64, zone: borrow Z) -> i64?          // on Cron

/// `cron`, with the job's expression read on `zone`'s clock instead of the scheduler's.
public fn cronIn(                                                                       // on Scheduler
    borrow mut this,
    expression: StringView,
    zone: Arc<dyn TimeZone + Send + Share>,
    job: Box<dyn Job + Send + Share>,
) -> Result<u32, ScheduleError>
```

- `due(at, zone: Zone)` and `next(after, zone: Zone)` stay, as `dueIn(at, zone)` and `nextIn(after, zone)`.
- `civil` and `offsetAt` are replaced by lib/core's conversion (`UnixTime.inZone`), which also gives the year that
  ADR 0002's `L` and `W` need.
- `next` keeps its rule for clock changes: a local time that a change skips does not come that day, one it repeats
  comes twice (the minute-by-minute scan over instants already does this; `resolve` is not needed).
- **Named zones.** ADR 0407's `time.TimeZone` is a struct of transitions. If that package implements lib/std's
  `TimeZone` interface for it (it depends on lib/std only, so it can), `scheduler.cronIn("0 9 * * *", Arc.create(ny)?,
  job)` works with no httpserver change and no dependency of httpserver on the database. If it does not, a program
  writes a five-line adapter (`struct NewYork { zone: time.TimeZone }` and its `offsetAt`).

### 2.2 If ADR 0390 is declined

httpserver makes its helpers public, as small as `Cron` needs, with an interface of its own for zones:

```ceesafe
/// What a zone is for a schedule: the seconds to add to UTC at an instant (Unix seconds).
public interface ZoneRules {
    fn offsetAt(borrow this, utc: i64) -> i32;
}
impl ZoneRules for Zone

/// A time on some clock, in the proleptic Gregorian calendar.
public struct CivilTime {
    public year: i64;
    public month: u32;      // 1 to 12
    public day: u32;        // 1 to 31
    public hour: u32;
    public minute: u32;
    public second: u32;

    /// The time `utc` (Unix seconds, any sign) shows on `zone`'s clock.
    public fn at(utc: i64, zone: borrow dyn ZoneRules) -> CivilTime
    /// The time `local` seconds after 1970-01-01T00:00 on a clock (any sign).
    public fn ofLocal(local: i64) -> CivilTime
    /// Seconds from 1970-01-01T00:00 to this time on its clock; null if a field is out of range.
    public fn local(borrow this) -> i64?
    /// The instant `zone`'s clock shows this time: the earlier of two in a fold, moved forward by the gap's length in
    /// a gap (ADR 0390 §2.6's rule). Null if a field is out of range.
    public fn instant(borrow this, zone: borrow dyn ZoneRules) -> i64?
    /// Sunday 0 to Saturday 6, as cron counts.
    public fn weekday(borrow this) -> u32
}

public fn isLeapYear(year: i64) -> bool
public fn daysInMonth(year: i64, month: u32) -> u32     // 0 for a month outside 1 to 12
```

and `Cron.dueIn`, `Cron.nextIn` and `Scheduler.cronIn` as in §2.1 with `ZoneRules` in place of `TimeZone`. A tz
database then plugs in through an adapter that implements `ZoneRules`.

## 3. Alternatives

- **Make `civil` and `offsetAt` public as they are.** They have no year and no way back from fields to an instant:
  not enough for `schedule:list` or a time window, and a third civil API beside ADRs 0390 and 0407.
- **A `Zone.Named(...)` variant** holding a database's zone: `Zone` is a plain copied value today, and a variant that
  holds an `Arc` makes every caller clone it; it would also tie httpserver to one database's type. An interface leaves
  the database to the program.
- **One zone per scheduler only** (today): Laravel's zone is per task; a program would need a scheduler per zone,
  each with its own loop and its own `run`.
- **Depend on CeeSafeLibs' `time`** and take its `TimeZone` directly: httpserver depends on no CeeSafeLibs package
  today, and the database is large; the interface keeps it optional.

## 4. Consequences

- The port drops its civil code with ADR 0390 (its §4 says so), and its zone handling for tasks becomes
  `scheduler.cronIn(expression, zone, job)`, or keeps its own scheduler and calls `cron.nextIn(after, zone)`.
- `Zone` stays, for the common cases and for compatibility.
- Size: §2.1 about 80 lines changed in `schedule.cee` and 60 of tests; §2.2 about 200 and 120.

## 5. Testing

The tests in `tests/schedule.cee` unchanged; with a test zone (an `offsetAt` that switches at a given instant, as New
York did on 2024-03-10T07:00Z and 2024-11-03T06:00Z): `0 2 * * *` skips the spring night and `30 1 * * *` comes twice
in the autumn, through `nextIn` and through a scheduler's `cronIn` job beside a UTC one; for §2.2, `CivilTime` round
trips for years before 1970, 29 February, and the fold and gap rules.

## 6. Questions for the owner

1. **Wait for ADR 0390 and take lib/std's `TimeZone` and civil types (§2.1), rather than publish httpserver's own
   (§2.2)?** Recommended: yes; §2.2 only if 0390 is declined.
2. **A zone per job (`Scheduler.cronIn`)?** Recommended: yes; the scheduler's zone stays the default.
3. **Should httpserver depend on a tz database to name zones itself (`Zone.named("America/New_York")`)?**
   Recommended: no; the program passes a zone that implements the interface.

## 7. As built (2026-12-17)

§2.1, on ADR 0390 as built on CeeSafe's branch `claude/laravel-gaps-std-adrs` (`lib/core/calendar.cee`,
`lib/std/host.cee`; spec `type-system.md` §26.32), built and tested with that branch's `ceesafec`.

- **Needs a compiler with ADR 0390.** 0.95.102 refuses `src/schedule.cee` (`'TimeZone' is not an interface`), so every
  package that uses httpserver's `src` (all but `ws/`) stops compiling with it. On the release with ADR 0390, the
  manifests' `ceesafec` minimum (`>=0.95.59`, `>=0.95.77` in `auth/`) becomes `>=` that release; it is not raised
  now, because the branch's compiler still reports 0.95.102 and would then refuse the package.
- **`impl TimeZone for Zone`**: `Utc` 0, `Fixed(s)` s, `Local` `Clock.localOffset`.
- **`Cron.dueIn<Z: TimeZone>(at, zone: borrow Z)` and `nextIn<Z: TimeZone>(after, zone: borrow Z)`**; `due` and
  `next` on a `Zone` call them. `next`'s rule for clock changes is unchanged (the scan over instants; `resolve` is
  not used).
- **`Scheduler.cronIn`** departs from §2.1's signature in one way: it is generic, `cronIn<Z: TimeZone + Send + Share>(
  expression, zone: Z, job)`, not `zone: Arc<dyn TimeZone + Send + Share>`. lib/std's `TimeZone.offsetAt` has no
  `@effects` list, so a call through `dyn TimeZone` may sleep (type-system.md §37.3), and the scheduler's `tick` is
  async: the checker refuses it (N0295). Taking `Z` by value lets httpserver wrap it in a private interface whose
  `offsetAt` is `@effects()`, checked for each `Z` where `cronIn` is called: `FixedZone`, `SystemZone`, `Zone` and a
  zone that computes from a table pass; one whose `offsetAt` blocks (reads a file) is refused at compile time,
  rather than stalling the event loop. A large zone shared by many jobs is passed as a small struct that holds an
  `Arc` to it. Each start of `Scheduler.service` shares the jobs' zones.
- **The owner's decision on this departure (2026-12-17):** ADR 0390 stays as accepted, with no `@effects` list on
  `TimeZone.offsetAt` (or `resolve`), and `cronIn` stays generic, `cronIn<Z: TimeZone + Send + Share>`. The
  alternative, amending 0390 to declare them `@effects(alloc)` so that `Arc<dyn TimeZone>` would do, was declined: it
  would have made `SystemZone` read the system's offset without blocking I/O and ADR 0407's tzdata zones load their
  rules up front.
- **The private civil code is gone**: `offsetAt(zone, t)`, `civil(local)` (Hinnant's days-to-civil), `isLeapYear`
  and `daysIn`. A private `civilAt(t, zone)` reads `OffsetDateTime.fromUnix(t, 0, zone.offsetAt(…))`'s `Date` and
  `TimeOfDay` (`Date.daysInMonth`, `weekday().daysFromSunday()`) into the fields `Cron` matches; null outside the
  years -9999 to 9999, where `next` answers null and `due` false. `nearestWeekday` and the `L`/`W`/`#` rules stay as
  decision 0002 built them.
- **Tests** (`tests/schedule.cee`, beside the earlier ones, unchanged): `cronOnAnyTimeZone`, with a zone that switches
  as New York did in 2024 (`0 2 * * *` skips 10 March; `30 1 * * *` comes at 05:30Z and 06:30Z on 3 November, then
  on the 4th; `dueIn` at each; values checked against Python's `zoneinfo`), `FixedZone`, `Zone` as a `TimeZone` and
  `SystemZone` against `Zone.Local`; and `aJobOnItsOwnZone`, a `cronIn` job beside a UTC one, through a scheduler's
  `tick`.
