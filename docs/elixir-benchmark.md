# httpserver against Elixir (Bandit), 2026-11-20

`tools/elixir_bench.py` against httpserver's bench server (`bench/`) and the same routes on Bandit with Plug
(`bench/elixir/`, no Phoenix). Raw results: `bench/elixir/results/2026-11-20-rq/` (one speed run, three fault runs;
the fault table gives the median of the three).

## The machine and the settings

- **rq**: Intel Xeon D-2123IT (4 cores, 8 threads, 2.2 GHz), 31 GB, Ubuntu 24.04.5, Linux 6.8.0-149. It also runs
  production services (a .NET site on 80/443, an API service, Docker containers), lightly loaded: the 1-minute load
  was 0.2 to 1.5 before each run, recorded in every row.
- **Each server** has CPUs 0, 1, 4, 5 (two physical cores, both hyperthreads): httpserver as 4 worker processes
  (`CW_PROCS=4`), Bandit as 4 schedulers (`+S 4:4`). **The load** (h2load, the clients, the script) has CPUs 2, 3, 6, 7.
- httpserver: ceesafec 0.82.0, CeeSafe.Web `9e83e4d`, its defaults (each connection an isolated task, a 10 ms slice,
  a 30 s bound, a worker replaced after 100 crashes) unless a row says otherwise.
- Bandit 1.15.0, Thousand Island 1.6.0, Plug 1.20.4, Jason 1.4.5 (`bench/elixir/mix.lock`), Elixir 1.20.5 on
  Erlang/OTP 29.1.2, a `mix release` in prod, Logger at `:error`.
- Both servers pass CeeSafe.Web's `benchmarks/servers/conform.py` (HTTP/1.1 and h2c) before anything is measured.

## Speed

(These are 0.82.0's numbers; the h2c rows in bold are fixed by CeeSafe's ADR 0191, below.)

h2load, 10 s after a 1 s warm-up, one request at a time on each connection (`-m 1`).

| mode | route | conns | httpserver req/s | Bandit req/s | ratio | httpserver p99 µs | Bandit p99 µs | RSS MiB (hs / Bandit) |
|---|---|---|---|---|---|---|---|---|
| h1 | small | 1 | 12691 | 9368 | 1.4× | 120 | 142 | 16 / 162 |
| h1 | small | 16 | 136674 | 47066 | 2.9× | 171 | 583 | 17 / 161 |
| h1 | small | 128 | 156978 | 48273 | 3.3× | 3721 | 3168 | 22 / 174 |
| h1 | 4k | 16 | 129293 | 46166 | 2.8× | 246 | 601 | 17 / 161 |
| h1 | 64k | 16 | 63620 | 34263 | 1.9× | 501 | 837 | 16 / 168 |
| h1 | stream (1 MiB) | 16 | 3173 | 1876 | 1.7× | 13814 | 11355 | 17 / 168 |
| h1 | json | 16 | 127010 | 41340 | 3.1× | 186 | 632 | 17 / 167 |
| h1 | json | 128 | 154764 | 41938 | 3.7× | 3575 | 3398 | 22 / 169 |
| h1 | echo (4 KiB) | 16 | 101859 | 42024 | 2.4× | 525 | 642 | 17 / 166 |
| h2c | small | 1 | 8284 | 5975 | 1.4× | 176 | 192 | 16 / 162 |
| h2c | small | 16 | 73524 | 22084 | 3.3× | 315 | 1394 | 19 / 172 |
| h2c | json | 16 | 69533 | 20162 | 3.4× | 368 | 1514 | 19 / 170 |
| h2c | echo | 16 | 61480 | 18908 | 3.3× | 434 | 1608 | 19 / 166 |
| h2c | small | 128 | **39831** | 24597 | 1.6× | 1928 | 9359 | 38 / 166 |
| h2c | 64k | 128 | **3615** | 21094 | 0.2× | 7777 | 9676 | 44 / 174 |
| h2c | stream | 16 | **804** | 1440 | 0.6× | 7222 | 19025 | 20 / 166 |
| h2c | stream | 128 | **166** | 1364 | 0.1× | 83685 | 101655 | 45 / 172 |

(Every row is in `speed.json`.) Over HTTP/1.1, httpserver serves 1.4× Bandit's rate on one connection and 1.7× to 3.7×
under concurrency, with a lower p99 up to 16 connections and about the same at 128, in a tenth of the memory
(15 to 25 MiB against 160 to 190). Bandit uses more CPU for one connection (1.07 cores against 0.6).

**The h2c rows in bold are not httpserver's speed: its workers were killed under them.** At 128 h2c connections (and
at 16 for `/stream`) the workers' heartbeats stop, and the supervisor kills each one 2 s later (`has not beaten:
killed after ms 2011`, signal 9), so the run is mostly reconnects. gdb on a worker that is about to be killed shows it
busy serving (`web_http2_handle`, `send`), not stuck. The cause is in CeeSafe's executor
(`runtime/hosted/ceesafe_rt_async.c`, `cee_exec_tasks`): it looks at its timers only when no task is ready, or after
a task is paused past its slice. A worker whose HTTP/2 tasks keep its queue full never runs its heartbeat's timer.
Under the same load Bandit loses nothing. (The `cpu_cores` of those rows, 0.02 to 0.04, is wrong too: a killed
worker's CPU time leaves the process tree that the script sums.)

## Faults

A fixed healthy load, 10 000 GET /small a second over 64 keep-alive connections, each request's latency counted from
when it was due, while a fault client runs beside it. A healthy request whose connection ends before any answer is
sent again once on a new connection, and counted as retried; none failed twice, in any run.

| server | fault | healthy p50 µs | p99 µs | p99.9 µs | healthy retried (of 100 000) | what the faulty requests got | peak RSS MiB | workers replaced |
|---|---|---|---|---|---|---|---|---|
| httpserver | none | 375 | 1534 | 2681 | 0 | | 19 | 0 |
| httpserver | 100 crashes/s | 484 | 1634 | 8831 | 186 | 1100 resets, each costing its connection | 38 | 8 |
| httpserver | 1000 crashes/s | 663 | 6706 | 14444 | 1565 | 11 000 resets | 53 | 83 |
| httpserver | 4 × /spin/100 in a loop | 545 | 1687 | 69123 | 0 | 336 spins, p50 100 ms | 19 | 0 |
| httpserver | 2 × /spin forever | 553 | 1530 | 2432 | 0 | still running | 19 | 0 |
| httpserver, per-request isolation | none | 352 | 1476 | 2316 | 0 | | 21 | 0 |
| httpserver, per-request isolation | 100 crashes/s | 371 | 1554 | 5638 | 147 | 1010 × 500, 90 resets; 118 connections for 1100 | 42 | 8 |
| httpserver, per-request isolation | 1000 crashes/s | 525 | 3421 | 8520 | 1180 | 10 287 × 500, 713 resets; 745 connections | 45 | 68 |
| httpserver, per-request isolation | 4 × /spin/100 | **6 213 650** | **9 889 994** | **9 959 145** | 0 | 440 spins, p50 101 ms | 22 | 0 |
| httpserver, 1 ms slice | 4 × /spin/100 | **3 632 544** | **6 101 054** | **6 139 100** | 0 | 440 spins, p50 100 ms | 19 | 0 |
| httpserver, 1 ms slice | 2 × /spin forever | 445 | 1464 | 2446 | 0 | still running | 19 | 0 |
| Bandit | none | 344 | 1441 | 4370 | 0 | | 166 | 0 |
| Bandit | 100 crashes/s | 354 | 1446 | 4123 | 0 | 1100 × 500, the connection closed after each | 166 | 0 |
| Bandit | 1000 crashes/s | 421 | 2533 | 5763 | 0 | 11 000 × 500, closed after each | 170 | 0 |
| Bandit | 4 × /spin/100 | 428 | 3721 | 7533 | 0 | 440 spins, p50 100 ms | 164 | 0 |
| Bandit | 2 × /spin forever | 451 | 3720 | 5028 | 0 | still running | 166 | 0 |

(The 1 ms slice's crash rows match the default's: `fault-*.json`.) The healthy client is Python, so the baseline's
p50 (340 to 380 µs) is mostly the client's own; the differences between rows are what the faults add.

- **A crash.** Bandit answers 500 and closes the connection; httpserver resets the connection (its default), or with
  per-request isolation (Web ADR 0017) answers 500 and keeps the connection, which Bandit does not. Neither lets a
  crash touch another client's request directly.
- **What crashes cost the healthy clients.** Bandit: nothing measurable at 100 a second, p99 1.4 → 2.5 ms at 1000.
  httpserver: every 100 crashes a worker is replaced (gap 2, the memory a crash leaks), and the worker it replaces
  drains, closing its healthy keep-alive connections. At 1000 crashes a second that is 83 replacements in 11 s and
  1.6 % of healthy requests retried on a new connection, with p99 rising to 6.7 ms (3.4 ms with per-request
  isolation). The memory is reclaimed (peak 53 MiB, back to about 20). Bandit's processes leak nothing, so it never
  replaces anything.
- **A request that computes.** Two requests that never end cost neither server anything measurable. Four that
  compute 100 ms at a time, back to back, cost Bandit a p99 of 3.7 ms. With httpserver's defaults they cost the
  p99.9 69 ms (two runs of three; 3.8 ms in the third). **With per-request isolation or a 1 ms slice, healthy
  requests waited 3.6 to 10 s, in all three runs**, while the spinning clients were served at once (440 spins,
  every one they asked for). The spinner's requests keep each worker's queue full, so like the h2c rows this looks
  like the executor not getting to what waits on sockets, or on timers, while some task is always ready; the exact
  path is not yet found.

## What this says about the gaps (docs/elixir-gaps.md)

*As first measured, on ceesafec 0.82.0. Points 2 and 3 are answered by the two sections after this one: CeeSafe's
ADR 0191 for the executor, and Web ADR 0019 with a 2 ms slice for recycling and latency. A third fault, found by
httpserver's CI with the 2 ms slice, is fixed by CeeSafe's ADR 0193 (0.84.1): the bound under a slice counted slices
times the slice, not the time a request ran.*

1. **Speed and memory** are httpserver's: 1.4 to 3.7× the rate over HTTP/1.1 and h2c at moderate concurrency, in a
   tenth of the memory.
2. **Gap 1 (fair preemption) is not closed.** Bandit's scheduler keeps every healthy p99 under 4 ms whatever the
   faulty requests do. httpserver's slice helps for a task that computes without end, but a busy executor still
   starves its socket waits and timers: seconds of latency with four spinners under per-request isolation or a short
   slice, and its supervisor killing healthy workers under h2c load. The fix is in CeeSafe's executor: collect events
   and due timers every so many resumes, or every slice's worth of time, whether or not a task was paused, not only
   when the queue is empty.
3. **Gap 2 (a crash's memory)** costs healthy clients reconnects under a high crash rate, through recycling. Recycling
   that drains a worker without closing its idle keep-alive connections at once (or hands them to the new worker)
   would remove most of the retries.
4. **Gap 5 (a 500 for a crash)** is closed by per-request isolation, which keeps the connection where Bandit closes
   it.

## After CeeSafe's ADR 0191 (2026-11-21)

The two starvations above were one cause in CeeSafe's executor, fixed by its ADR 0191 (ceesafec 0.83.0): a busy executor now collects socket events, wakes and due timers every
millisecond, and a task paused past its slice waits in a queue of its own, so the tasks woken behind it run first.
The same runs again, the bench built with that compiler, Bandit unchanged (`bench/elixir/results/2026-11-21-rq-adr0191/`):

| | before (0.82.0) | after (ADR 0191) | Bandit |
|---|---|---|---|
| h2c `/small`, 128 connections | 39 831 req/s, workers killed | **73 325 req/s**, none killed | 24 661 |
| h2c `/64k`, 128 connections | 3 615 req/s | **21 390 req/s** | 21 062 |
| h2c `/stream`, 16 connections | 804 req/s | **2 354 req/s** | 1 420 |
| h2c `/stream`, 128 connections | 166 req/s | **1 721 req/s** | 1 328 |
| h2c `/json`, 128 connections | 12 459 req/s | **68 931 req/s** | 22 802 |
| 4 × /spin/100, defaults: healthy p99 / p99.9 | 1.7 / 69 ms | 7.9 / **9.8 ms** | 3.9 / 7.5 ms |
| 4 × /spin/100, per-request isolation | 6.2 s p50, 9.9 s p99.9 | **0.4 ms p50, 1.5 / 4.6 ms** | |
| 4 × /spin/100, 1 ms slice | 3.6 s p50, 6.1 s p99.9 | **0.6 ms p50, 2.8 / 6.5 ms** | |

Every h2c row is now at least Bandit's rate (1.0× to 3.4×), with no worker killed in any run, and the HTTP/1.1 rows
are as before (1.1× to 3.7×). Under computing neighbours httpserver's healthy p99.9 is now Bandit's order (4.6 to
9.8 ms against 7.5), where it was 69 ms to 10 s. What is left of the gaps is recycling under a high crash rate
(1.5 % of healthy requests retried at 1000 crashes a second, unchanged) and the default slice's p99 (7.9 ms, a
neighbour waiting up to one 10 ms slice, against Bandit's 3.9).

## After CeeSafe.Web's Web ADR 0019 and a 2 ms slice (2026-11-21)

The two gaps left above, run again (three fault runs, medians; `bench/elixir/results/2026-11-21-rq-web0019/`; the
bench built with ceesafec 0.83.0 and CeeSafe.Web at Web ADR 0019's branch):

- **Recycling.** Web ADR 0019: when a worker drains, an idle keep-alive connection waits up to a second for its next
  request and answers it with `connection: close`, instead of closing under a client that had just sent on it.
- **The slice.** A 2 ms slice instead of 10, now `App`'s default.

| | before | after | Bandit |
|---|---|---|---|
| 1000 crashes/s: healthy requests retried (of 100 000) | 1 545 | **22** | 0 |
| 1000 crashes/s, per-request isolation: healthy p99 / p99.9 | 3.7 / 9.4 ms | **1.7 / 6.5 ms** | 1.8 / 5.2 ms |
| 1000 crashes/s, per-request isolation: crashes reset rather than answered 500 | 721 | **5** | 0 |
| 100 crashes/s: healthy requests retried | 152 | **5** | 0 |
| 4 × /spin/100: healthy p99 / p99.9, 2 ms slice | 7.9 / 9.8 ms (10 ms slice) | **1.5 / 3.1 ms** | 3.8 / 9.5 ms |
| 4 × /spin/100: how long each spin took | 100 ms | 105 ms | 100 ms |

`/small` over HTTP/1.1 at 128 connections answered 161 000 to 175 000 requests a second with a 10 ms slice and
155 000 to 175 000 with 2 ms (three alternating runs each): the same within the noise.

With these, httpserver's healthy requests are at Bandit's level or better in every fault run: a crash costs the
others about what it costs under Bandit, and a computing neighbour costs them less. What still differs is where
the crash's memory goes: Bandit frees it with the process, and httpserver replaces the worker every 100 crashes,
which now costs a handful of retried requests rather than one or two in a hundred.

## An independent benchmark, and CeeSafe.Web's Web ADR 0021 (2026-11-21)

An independent benchmark (not in this repository) ran httpserver at `f44fc0d` against Bandit and Cowboy on Linux,
each server on one core, under an open-loop healthy load of 3 000 requests a second over 30 keep-alive
connections, with its own load client written in Go. httpserver ran under the supervisor with one worker.

- **Speed and memory, as here:** HTTP/1.1 85 000 to 94 000 requests a second against Bandit's 20 000 to 21 000
  and Cowboy's 13 000 to 16 000; h2c 3.8 to 6.4 times Bandit's; 5 MiB idle against 133.
- **Memory a request takes** (two requests a second that each hold 256 MiB): with `app.budget(64 MiB)` the healthy
  p99 was 1.8 ms, and without a budget 154 ms. Bandit's was 33 s, and it died in one run of two; Cowboy's was 116 s.
- **Crashes: a second's tail.** At 20, 200 and 1 000 crashes a second, and with one, two or four workers, the healthy
  p99 was 0.8 to 0.9 s and the p99.9 1.0 s, against Bandit's 3.5 to 4.4 ms p99, and every worst case was 1 000 ms.

The tail was not recycling itself. Reproduced on the Xeon above, `bench` with one worker pinned to one core, with a
probe that logs each slow request beside the server's lines: at every replacement, the one request a client sent in
the turn the drain began was taken from its socket and dropped, and the connection closed when Web ADR 0019's
linger ended, a second later. The idle read was raced against the drain, and when both finished in one turn of the
executor the drain's error decided the race and the bytes were lost (on Linux's epoll; not on macOS). Before Web ADR
0019 that connection closed at once, and the request was sent again: the 1.2 to 1.5 % of healthy requests retried
above, and the 22 left after it, were most likely the same loss. Web ADR 0021 keeps a value that comes in the drain's
turn, for the idle read and for the accept loops (`drainBegun`, `drainTaken`).

The probe, before → after, at 3 000 healthy requests a second over 30 connections (10 to 12 s each):

| | healthy p99 | p99.9 | worst | requests over 100 ms |
|---|---|---|---|---|
| 20 crashes/s (three runs) | 0.4 → 0.3 ms | 823 → 2.0 to 4.3 ms | 1 003 → 7 to 12 ms | 182 → 0 |
| 200 crashes/s | 805 → 6.2 ms | 988 → 13.5 ms | 1 007 → 18 ms | 1 292 → 0 |
| 1 000 crashes/s | 767 → 13.2 ms | 987 → 18.4 ms | 1 015 → 24 ms | 958 → 0 |
| 200 crashes/s, per-request isolation | 675 → 0.4 ms | 973 → 1.4 ms | 1 003 → 3 ms | 787 → 0 |

The same benchmark also measured two other costs.

- **Beside requests that compute,** the 2 ms slice made the healthy median 2.4 ms against Bandit's 0.8: a request
  waited for the rest of the slice and the monitor's millisecond. CeeSafe's ADR 0203 (ceesafec 0.89.0) ends a slice
  when the worker has I/O to serve. Reproduced and measured on the Xeon, one worker on one core, 3 000 healthy
  requests a second beside two clients computing `/spin/200`: p50 1.81 → 0.30 ms, p99 3.41 → 1.35 to 1.56 ms (0.60 ms
  with two cores), the computing requests 201 ms, `/small`'s rate the same (71 881 against 72 178 a second).
- **Per-request isolation** serves 30 to 40 % fewer HTTP/1.1 requests a second than isolation per connection (57 000
  against 90 000 on one core; 47 000 against 72 800 here). Profiled on the Xeon, the extra 6 µs a request was the
  request task itself, not the messages between it and its connection. Two changes take part of it:
  - CeeSafe.Web's Web ADR 0022: a small response goes back with the request's kit, one message in place of three
    and no allocation for its body;
  - CeeSafe's ADR 0204 (ceesafec 0.91.0): the C locals of an async function's resume function are no longer zeroed
    at every resume (the relay's had 56, 3 042 bytes, each its own store); in this server's C, zeroed locals fell
    from 5 279 to 717.

  One worker on one core, `/small` at 64 connections, four alternating runs each: isolated 46 691 requests a second
  before, 48 534 with ADR 0204, 49 286 with Web ADR 0022, 51 280 with both (+10 %); direct 73 278 against 72 718, the
  same. What is left (about 4.5 µs a request) is spawning and waking the request's task and parsing its head a second
  time in it.

## Measurement notes

- h2load is not used under faults: when the server closes connections under it, as a worker being replaced does, it
  reported 0 requests for a run in which the server answered about 94 000.
- One speed run, so the speed rows carry the run-to-run noise of a shared machine (the three fault baselines differ by
  up to 2.5× at p99.9). The ratios are large enough not to depend on it; the latencies of the 128-connection rows do.

## With ceesafec 0.95.38 (2026-12-01)

The same speed run and three fault runs on the same machine (`bench/elixir/results/2026-12-01-rq-0953/`), the bench
built with ceesafec 0.95.38, CeeSafe.Web at `bbf01c4` (Web ADR 0021 and 0022 included), and httpserver with the
changes of CEESAFE_FINDINGS.md's last section; Bandit's release unchanged. Linux 6.8.0-151. The machine's 1-minute load
was 1.9 to 2.9 during the run, higher than the runs above (its other services), so read small differences as noise:
Bandit's own rows moved by up to 3 % between this run and the one before.

**Speed.** httpserver serves 1.4× to 3.6× Bandit's rate over HTTP/1.1 and 1.0× to 3.5× over h2c, failing no request, in
17 to 46 MiB against Bandit's 159 to 184. Against the ADR 0191 run above, most rows are within ±10 %; none of the
routes here compresses, so the new gzip encoder does not show.

| mode | route | conns | httpserver req/s | Bandit req/s | ratio | httpserver p99 µs | Bandit p99 µs |
|---|---|---|---|---|---|---|---|
| h1 | small | 1 | 14 130 | 9 269 | 1.5× | 120 | 141 |
| h1 | small | 128 | 153 946 | 48 528 | 3.2× | 3 757 | 2 995 |
| h1 | 64k | 16 | 60 140 | 34 704 | 1.7× | 551 | 812 |
| h1 | json | 128 | 153 443 | 42 058 | 3.6× | 3 703 | 3 641 |
| h1 | echo | 128 | 119 206 | 40 752 | 2.9× | 3 871 | 4 804 |
| h2c | small | 128 | 76 147 | 24 610 | 3.1× | 2 889 | 9 327 |
| h2c | 64k | 128 | 21 742 | 21 365 | 1.0× | 7 257 | 9 569 |
| h2c | stream | 128 | 1 734 | 1 356 | 1.3× | 91 232 | 102 815 |
| h2c | json | 16 | 70 454 | 20 210 | 3.5× | 348 | 1 522 |

**Faults** (medians of three; before = the Web ADR 0019 runs above):

| server | fault | healthy p50 / p99 / p99.9 µs | before | healthy retried (before) | peak RSS MiB |
|---|---|---|---|---|---|
| httpserver | none | 389 / 1 544 / 1 870 | 362 / 1 532 / 1 837 | 0 (0) | 21 |
| httpserver | 100 crashes/s | 442 / 1 583 / 7 848 | 411 / 1 590 / 9 153 | 0 (5) | 41 |
| httpserver | 1000 crashes/s | 664 / 5 808 / 12 656 | 634 / 3 712 / 14 054 | 0 (22) | 52 |
| httpserver | 4 × /spin/100 | 559 / 3 103 / 4 658 | 576 / 7 777 / 19 985 | 0 (0) | 21 |
| httpserver | 2 × /spin forever | 544 / 1 520 / 4 464 | 558 / 1 530 / 3 309 | 0 (0) | 21 |
| httpserver, per-request isolation | 1000 crashes/s | 449 / 1 809 / 5 603 | 482 / 1 704 / 6 540 | 0 (23) | 47 |
| httpserver, per-request isolation | 4 × /spin/100 | 485 / 1 517 / 3 197 | 489 / 1 561 / 4 253 | 0 (0) | 23 |
| Bandit | 1000 crashes/s | 412 / 1 764 / 5 207 | 416 / 1 846 / 5 227 | 0 (0) | 172 |
| Bandit | 4 × /spin/100 | 426 / 3 649 / 5 790 | 423 / 3 766 / 9 516 | 0 (0) | 166 |

(`httpserver-slice1` replaces the earlier `httpserver-slice2` rows; its rows are in the JSON.)

- **No healthy request was retried in any run** (5 to 23 before): the request lost in a drain's turn, which Web ADR
  0021 fixed (the section above), is gone in this measurement too. With per-request isolation every crash was
  answered 500 (11 000 of 11 000; 5 were resets before), over 732 connections.
- **Beside computing requests** httpserver's healthy p99 / p99.9 is now 3.1 / 4.7 ms with its defaults (7.8 / 20 ms
  before) and 1.5 / 3.2 ms with per-request isolation, against Bandit's 3.6 / 5.8: ADR 0203's end of a slice for I/O.
- **What is left: 1000 crashes a second with isolation per connection.** The healthy p99 is 5.8 ms against Bandit's
  1.8 (3.7 before; p99.9 12.7 against 14.1), while 84 workers are replaced in the run's 11 s. Per-request isolation
  keeps it at Bandit's level (1.8 ms). The crashes' memory peaks at 52 MiB, against 116 before.

## After ceesafec 0.95.41 and CeeSafe.Web's Web ADRs 0024 and 0025 (2026-12-01)

What was left above, worked through: the crash tail was the workers replaced every 100 crashes, each costing its
healthy keep-alive clients a reconnection, and the count existed because every crash leaked its connection's socket
and a worker stopped accepting near 1 024 of them (with recycling off, four workers took 4 035 of 11 000 crashing
connections and refused the rest). Per-request isolation leaked about 33 KB a crash that `leakedBytes` did not count,
so its workers would have grown without bound. ceesafec ADR 0289 (`closeCrashed`) and ADR 0290 (`Isolation.given`, the
root frame counted), released in 0.95.41, and Web ADR 0025 close the socket and count the memory; Web ADR 0024 sends
an HTTP/2 body with one copy. httpserver's `recycleCrashes` is now 0 by default, and workers are replaced on leaked
bytes (64 MiB). Run on the Xeon with the bench built from those branches (raw: `results-0025` on the machine, the
earlier builds' numbers from this page's runs):

| 1 000 crashes a second, healthy p99 / p99.9 | before | after | Bandit |
|---|---|---|---|
| isolation per connection | 5.8 / 12.7 ms (84 replacements) | **1.58 to 1.68 / 2.3 to 5.3 ms** (7 to 8) | 1.76 / 5.2 ms |
| isolation per request | 1.8 / 5.6 ms (68 replacements) | **1.51 to 1.59 / 4.1 to 4.8 ms** (4) | |
| peak RSS, four workers | 52 MiB | 167 to 219 MiB | 172 MiB |

One worker, 1 000 crashes: its descriptors 10 before and 10 after (1 010 before); what `leakedBytes` counts against what
RSS grew, 101 % per request (0 % before) and 112 % per connection (82 %).

| h2c, 128 connections | before | after | Bandit |
|---|---|---|---|
| `/64k` | 22 014 to 22 247 | **31 198 to 31 243** | 21 365 |
| `/stream` (1 MiB) | 1 737 to 1 758 | **2 132 to 2 154** | 1 356 |

(Two alternating runs of each build on the same machine, four workers on CPUs 0, 1, 4, 5, h2load on the others.)

## The whole run again, with the released ceesafec 0.95.41 (2026-12-01)

httpserver at c754ce2 (CeeSafe.Web 8b76973) built with the released ceesafec 0.95.41 (its SHA-256 checked against
the release's `SHA256SUMS`), Bandit's build unchanged, `tools/elixir_bench.py --speed` once and `--faults` three times
as above (raw: `bench/elixir/results/2026-12-01-rq-0541/`). Both servers pass the conformance checks before every run;
no request failed in any run.

**Speed.** httpserver is 1.3 to 3.6 times Bandit's rate over HTTP/1.1 and 1.3 to 3.5 times over h2c, at 17 to 44 MiB
against Bandit's 161 to 182 MiB. Against the 0.95.38 run above, most rows are within a few percent. h2c `/64k` moved
both ways: +34 % at 16 connections and +23 % at 128 (Web ADR 0024), and **−25 % on one connection** (5 582 responses
a second, from 7 404; 5 448 to 5 899 in three repeats). Web ADR 0024's grant of four frames costs that: a build with
a grant of one frame answers 7 827 to 7 950 on one connection and 23 000 to 28 400 at 16 and 128. Not the socket's
send buffer: `strace` shows every 64 KiB write taken whole. With one frame at a time the server copies the next piece
while the client parses the last; with four, the client waits for all of it. On one connection that overlap is the
difference; with more, the other streams fill it.

**Faults** (median of three runs; healthy clients' p50 / p99 / p99.9 in µs):

| 1 000 crashes a second | p50 / p99 / p99.9 | connections opened | workers replaced | peak RSS |
|---|---|---|---|---|
| httpserver, per connection | 628 / **1 642** / 4 349 | 186 | 6 | 188 MiB |
| httpserver, per request | 372 / **1 543** / 3 629 | 147 | 3 | 193 MiB |
| httpserver, 1 ms slice | 635 / 1 658 / 4 409 | 197 | 7 | 188 MiB |
| Bandit | 412 / 1 728 / 4 492 | 64 | | 170 MiB |
| *0.95.38, per connection* | *664 / 5 808 / 12 656* | *1 470* | *84* | *52 MiB* |

At 1 000 crashes a second httpserver's healthy p99 is now below Bandit's in every isolation mode, where it was 3.4
times it; its healthy clients reconnect 186 times in a run instead of 1 470. The price is memory: workers are now
replaced on leaked bytes (64 MiB each), not every 100 crashes, so the peak is that of Bandit. At 100 crashes a
second the tail is gone too (p99.9 1 950 µs per connection, from 7 848; 2 518 per request, from 4 114). The spinning
handlers are unchanged or better (p99 1 486 to 1 594 µs, against Bandit's 3 653 to 3 676).

**What it led to.** The empty DATA frame each response ended with, seen in the same traces, is gone: CeeSafe.Web's
Web ADR 0024 §7 (61209ba, which httpserver now uses) ends the stream with the body's last DATA frame when `send`
gives the whole body: h2c `/64k` 39 596 to 40 415 a second at 16 connections (30 391 to 33 712 before it) and 32 684
to 33 789 at 128 (26 944 to 27 145; Bandit 21 153), the builds alternated, two runs each. One connection does not
move (5 016 to 5 111).

### Again, with CeeSafe.Web 61209ba (2026-12-01)

httpserver at c5f440b, the same setup (raw: `bench/elixir/results/2026-12-01-rq-c5f4/`); conformance clean, no
request failed. httpserver is 1.1 to 3.8 times Bandit's rate over HTTP/1.1 and 1.3 to 3.5 times over h2c, at 17 to
45 MiB against 161 to 184. h2c `/64k`: 5 656 a second on one connection, 33 704 at 16, **31 496 at 128** (26 840 in
the run above; Bandit 21 322). At 1 000 crashes a second the healthy p99 is 1 490 to 1 639 µs in the three isolation
modes (Bandit 1 883), 132 to 205 reconnections a run.

Two rows look worse and are not: HTTP/1.1 `/64k` on one connection (6 552, from 9 566) answered 8 644 to 9 830 in
three repeats of that row alone; and `spin-100ms`'s p99 (median 3 294 µs per connection) is bimodal in every run so
far, about 1.5 or 3.0 to 3.4 ms (0.95.38's three: 3 103, 1 453, 3 176), so the median of three falls either way.

### Again, with CeeSafe.Web de8c8d0: Web ADRs 0026 and 0027 (2026-12-03)

httpserver at 91a2b5f, the released ceesafec 0.95.41 and Bandit's build as before (raw:
`bench/elixir/results/2026-12-03-rq-91a2/`); conformance clean, no request failed. CeeSafe.Web's Web ADR 0026 gathers
a streamed response's large writes before sending them, and Web ADR 0027 makes a turn of the HTTP/2 loop one wait and
a whole response one message.

- **Rate against Bandit:** 2.32 times over HTTP/1.1 (2.08 the run before) and 2.51 over h2c (2.10), from 1.3 to 3.7
  and 1.3 to 4.1 a row; httpserver itself 1.11 and 1.19 times the run before over the 18 rows of each.
- **Where it moved:** HTTP/1.1 `/stream` 2 524, 5 768 and 4 685 a second at 1, 16 and 128 connections (1 192, 3 086 and
  3 016; Bandit about 1 850); h2c `/small` at 16 and 128 connections 91 704 and 96 415 (68 986 and 74 742; Bandit about
  23 000), `/4k`, `/json` and `/echo` 19 to 37 % more, `/64k` 23 to 24 % more at 16 and 128.
- **Not moved:** h2c `/64k` on one connection (5 590). HTTP/1.1 `/echo` measured 11 to 19 % lower at 1 and 16
  connections, but three repeats of those rows gave 11 913 to 13 814 and 103 465 to 108 816, the range earlier runs
  had (its 4 KiB body is below the buffer, so neither ADR touches it).
- **Memory:** 17 to 97 MiB (Bandit 156 to 186); the most is h2c `/stream` at 128 connections, each response gathering
  up to 256 KiB (Web ADR 0026 §2.5).
- **Faults:** as before. At 1 000 crashes a second the healthy p99 is 1.53 to 1.62 ms in the three isolation modes
  (Bandit 1.68), no request failed; `spin-100ms` landed on its lower value this time (1.5 ms; one run of three 3.2 ms).
