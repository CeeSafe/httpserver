# httpserver ADR 0002 — Cron: the rule that joins the day fields, and `L`, `W` and `#`

- **Status:** **Accepted** by the owner, 2026-12-17 ("Accept all seven", with httpserver's five and sqlite's two),
  every question of §6 answered as recommended: (1) Vixie's rule stays the default, with `DayRule.WholeField` as an
  option; (2) `L`, `LW`, `nW`, `dL` and `d#k` in `parse` itself, each alone in its field; (3) no option to refuse the
  `@` aliases; (4) no way to show a `Cron`'s fields again. Proposed the same day.
- **Scope:** `src/schedule.cee` (`Cron`, `Scheduler.cron`). The civil-time part is ADR 0003.

## 1. Context

`Cron` reads five fields into bit sets. When both day fields are restricted a day that fits either is due, and a
field counts as restricted when it **does not start with `*`**: `Cron`'s documentation says so ("As in cron, when the
day of the month and the day of the week are both given (neither starts with `*`) …"), and it is Vixie cron's rule
(cronie's `entry.c` sets `DOM_STAR`/`DOW_STAR` when the field's first character is `*`, and `cron.c` then ANDs). So
`0 12 */2 * mon` is due on odd days that are Mondays.

That is not a bug, but it is not the only reading. POSIX's `crontab` speaks of a field "specified as an element or
list" without steps; libraries that take steps differ:

| Implementation | Union when | `0 12 */2 * mon` |
|---|---|---|
| Vixie cron, cronie; httpserver today | neither field starts with `*` | odd days that are Mondays |
| dragonmantank/cron-expression (Laravel's PHP scheduler); cronexpr and Laravel for Rust, per the port's gap list | neither field is exactly `*` | odd days, and every Monday |

The Laravel port needs the second, and reads such an expression as two `Cron`s and joins them. It also needs:

- `L` in the day of the month (`lastDayOfMonth('15:00')` is `0 15 L * *`), and `W` and `#` from `cron(...)`: the port
  reads `L` as `28-31` and checks the last day itself, and refuses `W` and `#`;
- no `@hourly`-style aliases (Laravel for Rust refuses them; `Cron.parse` reads them): the port refuses a field that
  starts with `@` itself, one line;
- the fields shown again (`schedule:list`): the port keeps the text it was given.

## 2. Decision

### 2.1 The day rule, as an option

```ceesafe
/// When the day of the month and the day of the week are both restricted, a day that fits either is due; this says
/// what restricted means.
public enum DayRule {
    /// The field does not start with `*` (Vixie cron, cronie): `*/2` is open. The default.
    FirstCharacter,
    /// The field is not exactly `*` (dragonmantank/cron-expression, cronexpr, Laravel): `*/2` is restricted.
    WholeField,
}

/// How `Cron.parseWith` reads an expression.
public struct CronSyntax {
    public days: DayRule;

    /// `DayRule.FirstCharacter`: what `Cron.parse` reads.
    public fn defaults() -> CronSyntax
}

/// `parse` with `syntax`'s rules.
public fn parseWith(text: StringView, syntax: CronSyntax) -> Cron?     // on Cron

/// Adds `job`, due by `cron`, parsed however the caller chose. The job's number, for `report`.
public fn cronParsed(borrow mut this, cron: Cron, job: Box<dyn Job + Send + Share>) -> Result<u32, ScheduleError>   // on Scheduler
```

`Cron` keeps its `openDay: bool`, now computed by the rule; `Cron.parse(text)` is `parseWith(text,
CronSyntax.defaults())`, so nothing that parses today changes meaning.

### 2.2 `L`, `W` and `#`

Accepted by `parse` and `parseWith` alike (no expression that parses today contains them), each **alone in its
field** (not in a list, a range or with a step, as Quartz and dragonmantank/cron-expression require):

| Field | Form | Due on |
|---|---|---|
| day of the month | `L` | the month's last day |
| day of the month | `LW` | the month's last weekday (Monday to Friday) |
| day of the month | `nW` (1 to 31) | the weekday nearest the `n`th within the month: a Saturday's is the Friday before (the Monday after, for the 1st), a Sunday's the Monday after (the Friday before, when that Monday is in the next month); none in a month without an `n`th |
| day of the week | `dL` (`5L`, `friL`) | the month's last `d` |
| day of the week | `d#k` (`1#2`, `mon#2`; `k` 1 to 5) | the month's `k`th `d`; none in a month without one |

Such a field is restricted under both day rules. `Cron` stays a plain value of bit sets: it gains two small fields,
the special day of the month (none, `L`, `LW`, `W` with its day) and of the week (none, `L` or `#` with its weekday
and count), which `onDay` asks after the sets. `Civil` gains the year, for the length of February.

### 2.3 Not changed

- **Aliases** stay: they are what `@daily` means everywhere that reads them, and a caller that refuses them checks
  for `@` (the port does). No option.
- **Showing the fields again**: not added. What a `schedule:list` shows is the text that was written (`*/15`, `mon`),
  which a `Cron` made of bit sets cannot give back; the caller keeps its text, as the port does.

## 3. Alternatives

- **Change the default to `WholeField`.** One rule fewer, and it is what the Laravel ecosystem and several libraries
  do; but it silently changes when existing expressions run (`*/2` with a weekday), against what the documentation
  promised and what an operator's crontab does. Question 1.
- **A whole dialect type** (`CronDialect.Vixie`, `.Quartz` with seconds and `?`): larger than what is asked; the
  struct leaves room for more options without a new function.
- **`L` and friends behind an option.** They cannot change any expression that parses today, so an option protects
  nothing.
- **`L-n`** (n days before the last, Quartz): not asked for, and dragonmantank/cron-expression does not take it; it
  can follow.

## 4. Consequences

- The port's two-`Cron` join and its `28-31` reading of `L` go: `Cron.parseWith(text, syntax)` with `WholeField`,
  and `L`, `W`, `#` read here.
- `next` still steps day by day for days that do not fit, so a `#` or `W` expression costs what `0 0 31 2 *` costs
  today (at most a day's step per day until the next fit), and its eight-year search bound holds (`5#5` fits within a
  year).
- Size: about 180 lines, and their tests.

## 5. Testing

The expected times worked out by a Python script that expands each field and steps with `datetime`, as for the
tests there now:

- `0 12 */2 * mon` under each rule (27 November 2023 against 15 November 2023, from `1700000000`);
- `0 15 L * *` across February of a leap year and not; `0 9 LW * *` for a month ending on a Sunday; `0 9 15W * *`
  where the 15th is a Saturday and a Sunday; `0 9 1W * *` on a Saturday 1st; `0 9 31W * *` in a 30-day month (none);
- `0 9 * * 5L`, `0 9 * * fri#2`, `0 9 * * mon#5` (months without a fifth Monday skipped);
- the union under `WholeField` of `L` with a weekday; refused: `L,5`, `1-LW`, `L/2`, `mon#6`, `mon#0`, `8L`, `32W`.

## 6. Questions for the owner

1. **Keep Vixie's rule as the default and offer the other, or switch?** Recommended: keep the default, add
   `CronSyntax` with `DayRule.WholeField`.
2. **Accept `L`, `LW`, `nW`, `dL` and `d#k` in `parse` itself?** Recommended: yes, each alone in its field.
3. **An option to refuse the `@` aliases?** Recommended: no; a caller checks for `@`.
4. **A way to show a `Cron`'s fields again?** Recommended: no; the caller keeps the text it parsed.

## 7. As built (2026-12-17)

`src/schedule.cee`: `DayRule`, `CronSyntax`, `Cron.parseWith` (`parse` is `parseWith` with the defaults) and
`Scheduler.cronParsed`; `Cron` gained the special day of the month (`L`, `LW`, `nW` with `n`) and of the week (`dL`,
`d#k`), asked by `onDayOfMonth` and `onDayOfWeek`; `Civil` gained the year and the month's length. `L` and `W` are
read in either case, as the names are. Tests in `tests/schedule.cee`: `theDayRulesAndTheMonthsDays` (each form, both
rules, and the refusals of §5) and `theSchedulerTakesAParsedExpression`; `whenACronExpressionIsNext` keeps Vixie's
rule for `0 12 */2 * mon`. The expected times were worked out with Python's `datetime`.
