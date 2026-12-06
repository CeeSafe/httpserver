# httpserver against Rust's servers and ASP.NET Core

2026-12-01, on the Xeon the Elixir benchmark uses (`docs/elixir-benchmark.md`): an Intel Xeon D-2123IT, 4 cores and
8 threads, Ubuntu 24.04. httpserver at `main` (CeeSafe.Web 61209ba) built with the released ceesafec 0.95.41, against:

| Server | What | Versions |
|---|---|---|
| Hyper | Hyper alone, no framework, hyper-util's auto builder | Hyper 1.12.0, hyper-util 0.1.21, Tokio 1.54.1 |
| Axum | `axum::serve` | Axum 0.8.9 on the same Hyper and Tokio |
| Actix Web | `HttpServer`, a worker per CPU | Actix Web 4.20.0, actix-http 3.22.0 |
| Kestrel | ASP.NET Core minimal APIs on Kestrel | .NET 10: SDK 10.0.404, runtime 10.0.15 |
| Bandit | Bandit with Plug, as in the Elixir benchmark | `bench/elixir/mix.lock` |

Rust 1.99.1, release builds (opt-level 3, one codegen unit, fat LTO). The servers are CeeSafe.Web's comparison
servers (its `benchmarks/servers` at ce4b659, Web ADR 0015 §6), copied into `bench/rust` and `bench/aspnet` with the
fault routes added (`/crash`, `/spin/:ms`, `/spin`, as `bench/elixir`'s router has them) and TLS left out. One change
of build: CeeSafe.Web builds the Rust servers with `panic = "abort"`, under which one `/crash` ends the whole process;
here they unwind, Rust's default and how these servers are deployed. Each framework's defaults are otherwise kept: no
catch-panic layer, no thread-pool tuning, Server GC and tiered PGO for .NET.

`tools/elixir_bench.py` ran everything, as for the Elixir benchmark: every server on CPUs 0, 1, 4, 5 (httpserver four
worker processes; Tokio, Actix and .NET sized by those CPUs; Bandit `+S 4:4`), the load on 2, 3, 6, 7, and no server
measured unless `conform.py` passes on it first (all six did, before every run). `--speed` once (h2load, 10 s after
a 1 s warm-up, one request at a time on each connection), `--faults` three times, medians given. Raw:
`bench/rust/results/2026-12-01-rq/`. No request failed in any speed row.

## What it says

- **HTTP/1.1: httpserver is level with the Rust servers on most rows, and behind on some.** Over the 18 rows, Hyper
  answers 1.20 times httpserver's rate, Axum 1.16, Actix 1.14; Kestrel 0.72 and Bandit 0.48. At 128 connections on
  `/small` all four are within 1.2 % (157 601 to 159 441 a second) at the same CPU a response (19 to 21 µs). The gaps:
  one connection (Hyper 18 553 against 14 129 on `/small`), and **`/stream`, where the Rust servers answer 1.8 to 2.4
  times httpserver's rate** (5 394 to 7 412 against 3 018 to 3 076 at 16 and 128 connections).
- **h2c: httpserver is clearly behind.** Hyper 1.46, Actix 1.43, Axum 1.38 times its rate. At 16 and 128
  connections the Rust servers answer 103 000 to 137 000 small responses a second where httpserver answers 74 000 to
  76 000, and `/64k` on one connection 12 000 to 13 000 against 5 572 (Web ADR 0024 §7's four-frame grant). Kestrel
  (0.75) and Bandit (0.48) are behind httpserver.
- **Memory:** the Rust servers peak at 3 to 9 MiB, httpserver at 17 to 45 (four processes), Kestrel at 73 to 132,
  Bandit at 159 to 185.
- **A handler that computes is httpserver's advantage.** With four handlers computing 100 ms each, on four server
  CPUs, the healthy clients' p99 is 1.6 ms on httpserver (its tasks are preempted), 3.6 ms on Bandit; on Hyper, Axum
  and Actix 10.1 s (p50 6.3 s), since a computing handler holds its Tokio or Actix worker until it returns, and on
  Kestrel 1.6 s while .NET's thread pool grows. With two handlers that never return, on a freshly started Hyper or Axum
  **no further request was answered** (all 64 healthy connections, and any new one, waited: reproduced by hand, below),
  Actix kept answering on its two free workers but left the 32 connections on the other two waiting, and httpserver,
  Kestrel and Bandit answered every request.
- **A crashing handler costs the Rust servers least.** A panic ends its connection's task, with no answer (as
  httpserver's per-connection isolation, where Kestrel, Bandit and httpserver's per-request isolation answer 500), and
  costs nothing else: 5 to 6 MiB at 1 000 crashes a second, no healthy client reconnected. httpserver keeps its
  healthy p99 there (1.5 to 1.6 ms, as Hyper, Axum and Actix) but at 178 to 188 MiB, since it replaces workers on
  leaked bytes, and 58 to 127 reconnections of healthy clients in a run.
- **Kestrel's baseline p99 (93 ms) is a cold process.** Every fault scenario starts a fresh server; on one Kestrel run
  three times in a row, the first 10 s have a p99 of 118 ms and the next two 1.55 and 1.54 ms. The other servers show
  no such start.

## Speed

**HTTP/1.1**, responses a second (p99 in µs):

| Route | Conns | httpserver | Hyper | Axum | Actix Web | Kestrel | Bandit |
|---|---:|---:|---:|---:|---:|---:|---:|
| `/small` | 1 | 14 129 (121) | **18 553** (89) | 13 364 (119) | 13 208 (115) | 13 099 (142) | 9 510 (142) |
| `/small` | 16 | 126 904 (341) | 127 476 (295) | 137 193 (225) | **140 069** (202) | 90 353 (632) | 47 973 (526) |
| `/small` | 128 | 157 601 (3 706) | 159 384 (2 011) | **159 441** (2 538) | 157 755 (3 655) | 106 525 (4 098) | 48 168 (3 083) |
| `/4k` | 1 | 12 695 (131) | **17 178** (99) | 12 629 (125) | 14 974 (115) | 10 827 (164) | 9 650 (147) |
| `/4k` | 16 | 125 425 (198) | **133 018** (272) | 119 504 (343) | 132 693 (370) | 82 609 (600) | 45 707 (634) |
| `/4k` | 128 | 143 532 (3 826) | **152 071** (2 743) | 143 049 (3 718) | 151 945 (3 757) | 89 847 (4 885) | 46 136 (3 318) |
| `/64k` | 1 | **8 347** (225) | 7 418 (217) | 7 651 (217) | 7 754 (215) | 5 481 (311) | 5 823 (224) |
| `/64k` | 16 | 62 828 (585) | **66 037** (476) | 64 938 (535) | 65 738 (517) | 35 560 (1 285) | 34 541 (841) |
| `/64k` | 128 | **66 699** (4 955) | 64 166 (5 054) | 65 745 (4 947) | 66 384 (4 972) | 32 086 (10 405) | 35 425 (4 062) |
| `/stream` | 1 | 1 193 (931) | **2 798** (489) | 2 652 (513) | 2 007 (596) | 831 (1 758) | 815 (2 014) |
| `/stream` | 16 | 3 076 (7 821) | **7 412** (5 154) | 7 384 (5 001) | 5 433 (4 907) | 2 948 (12 543) | 1 878 (12 734) |
| `/stream` | 128 | 3 018 (68 619) | 6 762 (39 721) | **6 933** (38 334) | 5 394 (36 487) | 2 625 (84 511) | 1 830 (97 663) |
| `/json` | 1 | 14 828 (121) | 14 101 (109) | **16 990** (105) | 15 320 (110) | 12 257 (151) | 8 686 (152) |
| `/json` | 16 | 133 622 (176) | 125 755 (294) | 139 409 (208) | **141 095** (159) | 93 526 (517) | 42 129 (594) |
| `/json` | 128 | 156 243 (3 500) | 158 338 (2 417) | 144 710 (3 743) | **158 482** (3 617) | 107 073 (3 890) | 42 014 (3 710) |
| `/echo` | 1 | 10 973 (152) | **12 792** (134) | 10 395 (148) | 11 903 (139) | 10 595 (168) | 7 868 (166) |
| `/echo` | 16 | 100 534 (605) | 108 541 (337) | 111 713 (360) | **116 392** (352) | 67 534 (770) | 41 650 (667) |
| `/echo` | 128 | 119 132 (3 909) | 128 648 (3 894) | **129 939** (3 862) | 122 324 (4 098) | 76 882 (4 850) | 41 297 (4 793) |

**h2c**, responses a second (p99 in µs):

| Route | Conns | httpserver | Hyper | Axum | Actix Web | Kestrel | Bandit |
|---|---:|---:|---:|---:|---:|---:|---:|
| `/small` | 1 | 8 803 (164) | 11 425 (127) | 9 835 (142) | **11 434** (129) | 9 198 (182) | 5 881 (203) |
| `/small` | 16 | 74 060 (440) | 119 214 (186) | 103 135 (432) | **120 428** (131) | 69 892 (655) | 22 245 (1 363) |
| `/small` | 128 | 76 137 (2 359) | 132 305 (1 831) | 121 967 (2 414) | **137 135** (2 187) | 76 315 (4 852) | 24 738 (9 257) |
| `/4k` | 1 | 9 087 (166) | 11 200 (131) | **11 718** (131) | 10 162 (144) | 7 091 (238) | 6 099 (194) |
| `/4k` | 16 | 70 163 (361) | **112 462** (280) | 105 643 (245) | 83 016 (698) | 42 382 (1 258) | 23 010 (1 312) |
| `/4k` | 128 | 69 926 (3 770) | **120 055** (3 487) | 112 846 (3 021) | 96 696 (4 100) | 45 717 (7 923) | 25 458 (9 242) |
| `/64k` | 1 | 5 572 (290) | **13 053** (98) | 12 619 (101) | 12 064 (103) | 3 801 (417) | 4 184 (292) |
| `/64k` | 16 | 36 974 (1 004) | **44 113** (784) | 42 839 (757) | 39 618 (794) | 20 317 (2 871) | 19 280 (1 526) |
| `/64k` | 128 | 30 646 (7 003) | **45 879** (5 442) | 43 899 (5 690) | 41 985 (4 526) | 17 905 (15 735) | 21 345 (9 301) |
| `/stream` | 1 | 979 (1 139) | 500 (2 343) | 490 (2 305) | **1 289** (995) | 720 (2 783) | 598 (2 009) |
| `/stream` | 16 | 2 321 (8 359) | 3 456 (7 894) | 3 458 (7 824) | **3 549** (6 610) | 1 401 (26 638) | 1 438 (18 529) |
| `/stream` | 128 | 2 081 (66 416) | 3 463 (67 436) | 3 471 (66 134) | **3 519** (41 684) | 1 260 (173 634) | 1 356 (102 708) |
| `/json` | 1 | 8 681 (177) | **11 410** (127) | 10 165 (130) | 11 409 (134) | 9 690 (182) | 5 488 (215) |
| `/json` | 16 | 68 916 (366) | 116 754 (193) | 109 822 (259) | **117 627** (144) | 66 238 (709) | 20 056 (1 537) |
| `/json` | 128 | 71 992 (3 079) | **129 108** (1 973) | 121 918 (2 279) | 119 898 (3 996) | 78 629 (4 577) | 22 718 (9 836) |
| `/echo` | 1 | 6 809 (214) | 9 331 (156) | 9 164 (161) | **9 439** (167) | 6 575 (270) | 5 124 (227) |
| `/echo` | 16 | 63 370 (392) | **95 807** (330) | 84 714 (493) | 78 037 (283) | 33 351 (1 873) | 18 946 (1 595) |
| `/echo` | 128 | 58 266 (3 443) | **95 724** (3 581) | 92 079 (3 729) | 79 562 (3 933) | 33 882 (9 886) | 20 368 (10 754) |


| | httpserver | Hyper | Axum | Actix Web | Kestrel | Bandit |
|---|---:|---:|---:|---:|---:|---:|
| Rate against httpserver, HTTP/1.1 (geometric mean of 18 rows) | 1.00 | 1.20 | 1.16 | 1.14 | 0.72 | 0.48 |
| Rate against httpserver, h2c | 1.00 | 1.46 | 1.38 | 1.43 | 0.75 | 0.48 |
| Peak RSS, MiB (least to most over the rows) | 17 to 45 | 3 to 8 | 3 to 9 | 3 to 9 | 73 to 132 | 159 to 185 |
| CPU µs a response, HTTP/1.1 `/small` at 128 | 21.2 | 20.0 | 21.0 | 19.1 | 33.6 | 80.1 |

## Faults

As in `docs/elixir-benchmark.md`: 10 000 healthy requests a second of `/small` over 64 keep-alive connections, each
request's latency counted from when it was due, while a fault client runs beside it, a fresh server for each.
`crash-N/s` asks for `/crash` N times a second from 32 keep-alive connections; `spin-100ms` has four clients asking
for `/spin/100` in a loop; `spin-forever` makes two requests to `/spin`, which never end, at the start.

| Healthy p99 / p99.9, ms (median of 3) | httpserver | httpserver, per request | Hyper | Axum | Actix Web | Kestrel | Bandit |
|---|---:|---:|---:|---:|---:|---:|---:|
| baseline | 1.5 / 2.0 | 1.5 / 2.4 | 1.6 / 2.9 | 1.6 / 2.0 | 1.6 / 1.9 | 93.5 / 125.0 | 1.4 / 3.9 |
| crash-100/s | 1.6 / 2.1 | 1.5 / 3.3 | 1.6 / 2.6 | 1.6 / 1.9 | 1.6 / 1.8 | 1.7 / 6.2 | 1.4 / 3.5 |
| crash-1000/s | 1.6 / 3.6 | 1.5 / 3.5 | 1.6 / 2.4 | 1.6 / 4.0 | 1.6 / 2.7 | 1.6 / 7.2 | 2.0 / 4.8 |
| spin-100ms | 1.6 / 4.1 | 1.5 / 3.9 | 10109.6 / 10174.7 | 10117.2 / 10171.6 | 10130.6 / 10181.8 | 1645.8 / 1686.7 | 3.6 / 10.3 |
| spin-forever | 1.5 / 2.6 | 1.5 / 2.0 | **none answered** | **none answered** | 1.5 / 1.9 | 2.3 / 10.7 | 3.5 / 4.7 |
| spin-100ms, healthy p50, ms | 0.5 | 0.5 | 6 259.7 | 6 278.7 | 6 334.2 | 743.1 | 0.4 |
| crash-1000/s: what a crashing request gets | connection closed | 500 | connection closed | connection closed | connection closed | 500 | 500 |
| crash-1000/s: healthy reconnections | 127 | 58 | 0 | 0 | 0 | 0 | 0 |
| crash-1000/s: peak RSS, MiB | 188 | 178 | 5 | 6 | 5 | 78 | 171 |
| spin-forever: healthy requests left waiting | 0 | 0 | 100 000 | 100 000 | 32 | 0 | 0 |

**spin-forever on Hyper and Axum, by hand.** On a fresh server, two requests to `/spin`, then 64 connections at once
asking for `/small` (3 s each), then one more: Hyper and Axum answered none of the 65, twice each; Actix answered 32
of the 64 and the one after. When the connections had served requests before the two began, Hyper and Axum went on
answering them, and new ones; so the order matters, and the row above is the case of a fresh server whose first
requests block. The cause in Tokio was not looked into.

## Running it

```sh
(cd bench && ceesafec build)
(cd bench/elixir && MIX_ENV=prod mix release)
(cd bench/rust && cargo build --release --locked)
(cd bench/aspnet && dotnet publish -c Release -o out)    # SDK 10.0.404 (global.json); CW_DOTNET names its dotnet
python3 tools/elixir_bench.py --speed --servers httpserver,bandit,hyper,axum,actix,kestrel --json speed.json
python3 tools/elixir_bench.py --faults --fault-servers httpserver,httpserver-req,bandit,hyper,axum,actix,kestrel \
    --json faults.json
```

## After CeeSafe.Web's Web ADRs 0026 and 0027 (2026-12-02)

The same run, the same machine and versions, with httpserver at CeeSafe.Web de8c8d0: Web ADR 0026 gathers a streamed
response's large writes (256 KiB) before sending them, Web ADR 0027 makes a turn of the HTTP/2 serving loop one wait
and a whole response one message (raw: `bench/rust/results/2026-12-02-rq/`). Every server passed `conform.py` before
every run; no request failed.

| Rate against httpserver (geometric mean of 18 rows) | httpserver | Hyper | Axum | Actix Web | Kestrel | Bandit |
|---|---:|---:|---:|---:|---:|---:|
| HTTP/1.1, 2026-12-01 | 1.00 | 1.20 | 1.16 | 1.14 | 0.72 | 0.48 |
| HTTP/1.1, 2026-12-02 | 1.00 | 1.07 | 1.05 | 1.02 | 0.65 | 0.43 |
| h2c, 2026-12-01 | 1.00 | 1.46 | 1.38 | 1.43 | 0.75 | 0.48 |
| h2c, 2026-12-02 | 1.00 | 1.23 | 1.17 | 1.20 | 0.63 | 0.40 |

| Route | Conns | httpserver 2026-12-01 | httpserver 2026-12-02 | Hyper, Axum, Actix Web 2026-12-02 |
|---|---:|---:|---:|---:|
| h2c `/small` | 1 | 8 803 | **9 614** | 11 317 to 11 555 |
| h2c `/small` | 16 | 74 060 | **91 082** | 111 143 to 113 836 |
| h2c `/small` | 128 | 76 137 | **95 965** | 122 658 to 133 612 |
| h2c `/4k` | 1 | 9 087 | **10 001** | 10 822 to 11 378 |
| h2c `/4k` | 16 | 70 163 | **86 262** | 88 363 to 113 683 |
| h2c `/4k` | 128 | 69 926 | **86 822** | 98 366 to 115 155 |
| h2c `/64k` | 1 | 5 572 | **5 308** | 11 713 to 13 092 |
| h2c `/64k` | 16 | 36 974 | **44 726** | 39 922 to 44 136 |
| h2c `/64k` | 128 | 30 646 | **39 489** | 41 761 to 46 126 |
| h2c `/stream` | 1 | 979 | **1 498** | 486 to 1 301 |
| h2c `/stream` | 16 | 2 321 | **2 495** | 3 415 to 3 554 |
| h2c `/stream` | 128 | 2 081 | **2 527** | 3 460 to 3 543 |
| h2c `/json` | 1 | 8 681 | **9 486** | 10 829 to 12 242 |
| h2c `/json` | 16 | 68 916 | **85 221** | 102 760 to 116 444 |
| h2c `/json` | 128 | 71 992 | **91 818** | 120 457 to 135 460 |
| h2c `/echo` | 1 | 6 809 | **7 808** | 8 909 to 10 568 |
| h2c `/echo` | 16 | 63 370 | **76 169** | 72 982 to 96 855 |
| h2c `/echo` | 128 | 58 266 | **73 272** | 79 360 to 101 290 |
| HTTP/1.1 `/stream` | 1 | 1 193 | **2 505** | 2 000 to 2 802 |
| HTTP/1.1 `/stream` | 16 | 3 076 | **5 951** | 5 340 to 7 429 |
| HTTP/1.1 `/stream` | 128 | 3 018 | **4 781** | 5 422 to 7 219 |

- **HTTP/1.1:** the Rust servers' lead is 2 to 7 % over the 18 rows, from 14 to 20 %. `/stream`, where it was largest,
  is 58 to 110 % faster than the day before; at 128 connections the Rust servers still answer 13 to 51 % more.
- **h2c:** their lead is 17 to 23 %, from 38 to 46 %; on `/small`, `/4k`, `/json` and `/echo` at 16 and 128 connections
  httpserver answers 20 to 28 % more than the day before, and `/64k` at 16 connections now matches them. `/64k` on one connection is still
  less than half their rate (Web ADR 0024's four-frame grant: the client waits for the whole 64 KiB).
- **Memory:** the price of gathering is at most 256 KiB a streaming response. At 128 connections on `/stream`,
  httpserver's four workers peaked at 95 MiB over h2c (44 the day before) and 55 MiB over HTTP/1.1 (24); every other
  row is as before (17 to 46 MiB). The Rust servers stay at 3 to 9 MiB.
- **Faults:** unchanged. httpserver's healthy p99 at 1 000 crashes a second 1.5 to 1.6 ms, Hyper, Axum and Actix Web's
  1.6 ms; with four handlers computing 100 ms, httpserver 1.5 to 3.6 ms (the two values that row has always taken), the
  Rust servers 9.3 to 10.1 s; two handlers that never return still left a fresh Hyper or Axum answering nothing.

## On another machine, after the h2c and memory work (2026-12-05)

The whole run again on a second machine, with everything that followed the 2026-12-02 run: CeeSafe.Web `87c0b58`
(Web ADR 0027 §7, HTTP/2 messages kept small; Web ADR 0029, a stream gathers one 64 KiB grant at a time) and ceesafec
0.95.52 (ADRs 0304 and 0306, the slice's stack and clock; ADR 0307, glibc's trim). Raw:
`bench/rust/results/2026-12-05-hanan/`.

The machine is an AMD Ryzen 5 PRO 3600 (6 cores, 12 threads), Debian 12, kernel 6.1. Its cores sit in two groups of
three: the servers ran on CPUs 0, 1, 6, 7 (two cores of one group), the load on 3, 4, 9, 10 (two of the other), so the
layout matches the Xeon's: four server CPUs on two cores. The machine also runs services of its own in containers,
left running and free to use any CPU; they were near idle (load average 0.3 before the run). Versions as before
(Rust 1.99.1, the same crates, .NET runtime 10.0.15, OTP 29 and Elixir 1.20.5, OTP built from source for Debian's
glibc), except h2load: nghttp2 1.52.0, Debian's, where the Xeon has 1.59.0. Every server passed `conform.py` before
every run; no request failed in any row.

**The rates are not comparable with the Xeon's**, only the ratios within each run: a different CPU, kernel and h2load.

| Rate against httpserver (geometric mean of 18 rows) | httpserver | Hyper | Axum | Actix Web | Kestrel | Bandit |
|---|---:|---:|---:|---:|---:|---:|
| HTTP/1.1, 2026-12-02 (Xeon) | 1.00 | 1.07 | 1.05 | 1.02 | 0.65 | 0.43 |
| HTTP/1.1, 2026-12-05 (Ryzen) | 1.00 | 1.02 | 1.04 | 0.95 | 0.70 | 0.41 |
| h2c, 2026-12-02 (Xeon) | 1.00 | 1.23 | 1.17 | 1.20 | 0.63 | 0.40 |
| h2c, 2026-12-05 (Ryzen) | 1.00 | 0.96 | 0.91 | 0.93 | 0.61 | 0.34 |

Split by kind of route (geometric means of 12 and 6 rows, Hyper, Axum, Actix Web):

| | small responses (`/small`, `/4k`, `/json`, `/echo`) | large ones (`/64k`, `/stream`) |
|---|---|---|
| HTTP/1.1, Xeon 2026-12-02 | 1.04, 1.02, 1.04 | 1.12, 1.13, 1.00 |
| HTTP/1.1, Ryzen 2026-12-05 | 0.94, 0.96, 0.93 | 1.20, 1.20, 1.00 |
| h2c, Xeon 2026-12-02 | 1.30, 1.22, 1.18 | 1.10, 1.07, 1.24 |
| h2c, Ryzen 2026-12-05 | 1.09, 1.02, 1.02 | 0.74, 0.73, 0.78 |

h2c, responses a second:

| Route | Conns | httpserver | Hyper | Axum | Actix Web | Kestrel | Bandit |
|---|---:|---:|---:|---:|---:|---:|---:|
| `/small` | 1 | 19 122 | 21 967 | 20 900 | 21 252 | 15 429 | 9 910 |
| `/small` | 16 | 136 230 | 154 914 | 141 273 | 155 804 | 105 633 | 31 368 |
| `/small` | 128 | 158 258 | 169 316 | 151 315 | 170 927 | 126 837 | 32 481 |
| `/4k` | 16 | 122 755 | 146 000 | 131 945 | 105 889 | 63 082 | 31 775 |
| `/64k` | 1 | 13 120 | 12 321 | 12 008 | 10 556 | 7 279 | 6 995 |
| `/64k` | 16 | 59 946 | 48 691 | 46 912 | 45 575 | 33 242 | 27 091 |
| `/64k` | 128 | 68 615 | 50 864 | 48 617 | 47 085 | 32 135 | 28 444 |
| `/stream` | 1 | 1 560 | 659 | 656 | 1 094 | 955 | 666 |
| `/stream` | 16 | 4 602 | 3 641 | 3 630 | 3 754 | 2 040 | 1 709 |
| `/stream` | 128 | 4 136 | 3 689 | 3 669 | 3 761 | 2 172 | 1 722 |
| `/json` | 128 | 151 360 | 163 967 | 151 276 | 170 974 | 125 311 | 30 453 |
| `/echo` | 128 | 131 550 | 136 271 | 122 809 | 107 435 | 65 824 | 28 439 |

HTTP/1.1 `/stream`, where the Rust servers still lead: 2 311, 5 370 and 5 237 a second at 1, 16 and 128 connections,
against Hyper's 2 846, 8 292 and 8 370 (Actix Web 1 768, 6 437, 6 010).

- **h2c: httpserver is level with the Rust servers on this machine**, from 17 to 23 % behind on the Xeon. On large
  responses it is ahead: `/64k` at 16 and 128 connections 23 to 46 % above them, `/stream` 10 to 27 %, and `/64k` on
  one connection, less than half their rate on the Xeon (Web ADR 0024's grant), now 6 to 24 % above. On small
  responses at 16 and 128 connections Hyper still answers 4 to 22 % more, Actix Web from 18 % less to 17 % more,
  Axum from 7 % less to 11 % more. At 128
  connections on `/small` httpserver takes 23.4 µs of CPU a response, Hyper 21.4, Actix Web 21.5, Axum 24.4.
- **HTTP/1.1: level**, the Rust servers 0.95 to 1.04 times httpserver's rate. httpserver is ahead on one connection
  (`/small` 23 900 against 20 653 to 23 394) and level at 16 and 128; `/stream` is the one route where Hyper and Axum
  stay well ahead (1.54 to 1.60 times at 16 and 128 connections).
- **Which part is the machine:** this run cannot separate the week's changes from the change of machine. The
  one-worker measurements on the Xeon (CEESAFE_FINDINGS.md, "After ADRs 0304 and 0306") give the changes alone:
  about +20 % on h2c's small responses, `/64k` steady at Hyper's rate, `/stream` +20 %.
- **Memory:** httpserver's four workers 17 to 67 MiB (67 on h2c `/stream` at 128 connections, 95 on the Xeon before
  Web ADR 0029), the Rust servers 2 to 10, Kestrel 79 to 135, Bandit 162 to 189.
- **Faults (median of three runs):** as on the Xeon. With four handlers computing 100 ms, httpserver's healthy p99
  1.46 ms (both isolation modes, all three runs), Bandit 1.37, Kestrel 533 to 710 ms, Hyper, Axum and Actix Web 9.2 to
  10.0 s. Two handlers that never return: Hyper answered nothing in all three runs, Axum in two of three, Actix Web
  left 32 connections waiting; httpserver, Kestrel and Bandit answered everything. At 1 000 crashes a second
  httpserver keeps a p99 of 1.45 ms but peaks at 202 MiB and its healthy clients opened 152 connections (88
  reconnections; none retried a request), against Hyper's 7 MiB and 64 connections.

## HTTP/1.1 `/stream` without the copy (2026-12-05)

The run above left one large gap on the Ryzen: HTTP/1.1 `/stream` (1 MiB as 64 writes of one 16 KiB piece), where
Hyper answered 8 292 a second at 16 connections against httpserver's 5 370. A profile of one worker found the kernel's
time level with Hyper's (381 µs a response against 364) and 63 µs of httpserver's 78 µs of user time in `memcpy`:
CeeSafe.Web copied each write into a 256 KiB vector to send it with the next ones (Web ADR 0026), where Hyper queues
its `Bytes` and hands them to `writev` uncopied.

Two changes take the copy out:

- **ceesafec 0.95.54** (CeeSafe ADR 0314): lib/std's `IoList`, a vectored send of any number of parts (`IoParts` holds
  eight), each step up to the system's `IOV_MAX`.
- **CeeSafe.Web ADR 0030** (`0fc930a`): `Exchange.writeShared(Arc<Vector<u8>>)`. Over HTTP/1.1 the exchange keeps the reference
  and sends up to `Limits.keptBytes` (1 MiB) of kept pieces, with whatever was written before them, in one send.
  The bench's `/stream` now writes its piece with `writeShared(this.piece.clone())`, as Hyper's server writes `Bytes`.

Measured on the Ryzen as before (one worker on CPU 0, or four on 0, 1, 6, 7; h2load on 3, 4 or 3, 4, 9, 10; 8 s after a
1 s warm-up). The old bench and the new one were both built by ceesafec 0.95.54 and run interleaved:

| HTTP/1.1 `/stream` | before | after | Hyper |
|---|---|---|---:|
| 1 CPU, 16 connections | 2 455, 2 432, 2 423 (457 to 463 µs of CPU a response) | **3 336, 3 330, 3 325** (336 to 337 µs) | 2 963 (379 µs) |
| 1 CPU, 128 connections | 2 152, 2 277 | **3 336, 3 278** | 3 052 |
| 4 CPUs, 16 connections | 5 445, 5 147 | **8 406, 8 614** | 8 237 |
| peak resident size, 1 CPU, 128 connections | 39.4 MB | **10.8 MB** | |

So `/stream` goes from 0.82 times Hyper's rate to 1.12 on one CPU, and from 0.64 to 1.03 on four, with a quarter of
the memory. h2c is unchanged: there `writeShared` is `write` (Web ADR 0030 §2.1), and a stream's pieces cross to the
connection's task as owned vectors (Web ADR 0024).

## The whole run again, after the `/stream` change (2026-12-06)

The same machine and layout as on 2026-12-05, every server built as before, httpserver with CeeSafe.Web `0fc930a` and
ceesafec 0.95.54 (its `/stream` writing shared pieces, Web ADR 0030). Every server passed `conform.py`; no request
failed. Raw: `bench/rust/results/2026-12-06-hanan/`.

| Rate against httpserver (geometric mean of 18 rows) | httpserver | Hyper | Axum | Actix Web | Kestrel | Bandit |
|---|---:|---:|---:|---:|---:|---:|
| HTTP/1.1, 2026-12-05 | 1.00 | 1.02 | 1.04 | 0.95 | 0.70 | 0.41 |
| HTTP/1.1, 2026-12-06 | 1.00 | 1.00 | 1.00 | 0.94 | 0.67 | 0.39 |
| h2c, 2026-12-05 | 1.00 | 0.96 | 0.91 | 0.93 | 0.61 | 0.34 |
| h2c, 2026-12-06 | 1.00 | 0.95 | 0.90 | 0.90 | 0.61 | 0.33 |

HTTP/1.1 `/stream`, responses a second (2026-12-05's httpserver in brackets):

| Conns | httpserver | Hyper | Axum | Actix Web | Kestrel | Bandit |
|---:|---:|---:|---:|---:|---:|---:|
| 1 | **3 327** (2 311) | 2 877 | 2 866 | 1 827 | 1 181 | 826 |
| 16 | **8 316** (5 370) | 8 307 | 8 248 | 6 368 | 3 793 | 2 187 |
| 128 | **8 639** (5 237) | 8 357 | 8 381 | 5 968 | 3 782 | 2 209 |

Its peak there is 17 to 25 MiB, from 18 to 56. The other routes are within the run-to-run spread of the 2026-12-05
run: the largest moves are HTTP/1.1 `/json` at one connection (23 916, from 27 773), `/small` and `/echo` at 16
(164 201 and 130 949, from 178 264 and 141 817), which the change does not touch, and h2c `/64k` at 16 (65 698,
from 59 946). The fault runs read as before: no request failed for httpserver; with handlers that never return, Hyper
and Axum answered nothing.

## After an HTTP/2 stream costs less, and connections are balanced (2026-12-06, evening)

The same machine, layout and script as the morning's run. httpserver is at `8c13264`: CeeSafe.Web `ceb684c` and
ceesafec 0.95.59. Two changes since the morning:
- **Web ADR 0031**: an h2c stream starts for less, and a reset cancels its task directly, with no race per stream.
- **Connection balancing** (`a0d7c07`): a worker with at least two more connections than another waits up to 2 ms
  before it accepts.

The other servers are the same builds. Every server passed `conform.py`, and no request failed. Raw results are in
`bench/rust/results/2026-12-06-hanan-ceb684c/`.

| Rate against httpserver (geometric mean of 18 rows) | httpserver | Hyper | Axum | Actix Web | Kestrel | Bandit |
|---|---:|---:|---:|---:|---:|---:|
| HTTP/1.1, morning | 1.00 | 1.00 | 1.00 | 0.94 | 0.67 | 0.39 |
| HTTP/1.1, evening | 1.00 | 0.95 | 0.96 | 0.91 | 0.66 | 0.37 |
| h2c, morning | 1.00 | 0.95 | 0.90 | 0.90 | 0.61 | 0.33 |
| h2c, evening | 1.00 | 0.93 | 0.89 | 0.89 | 0.59 | 0.32 |

httpserver's own rate rose 2.8 % over HTTP/1.1 and 2.7 % over h2c (geometric means). The others' rates stayed within
1 % of the morning's, except Hyper and Axum over HTTP/1.1, which fell 2.3 and 1.8 %, mostly in single-connection rows.
So about half of the HTTP/1.1 ratios' move (1.00 to 0.95 for Hyper) is the Rust servers' run-to-run spread. Responses a second at 16 connections, where both changes show (the morning's in brackets):

| Route | HTTP/1.1 httpserver | HTTP/1.1 Hyper | h2c httpserver | h2c Hyper |
|---|---:|---:|---:|---:|
| `/small` | **183 084** (164 201) | 181 237 | 143 665 (134 540) | 153 727 |
| `/json` | 175 630 (167 747) | 180 407 | 134 733 (129 617) | 150 523 |
| `/echo` | 146 421 (130 949) | 153 380 | 113 454 (104 448) | 128 322 |
| `/4k` | 154 077 (163 877) | 174 805 | 133 982 (118 068) | 146 749 |

The HTTP/1.1 gains at 16 connections are balancing's: Web ADR 0031 changes only h2c. Over h2c, small responses (`/small`, `/json`, `/echo`, `/4k`) gain 4 to 13 % at 16
connections and 2 to 4 % at 128. `/64k` and `/stream` are unchanged. That fits the one-worker measurement of ADR 0031 (+3.1 %), with balancing
adding to it.

h2c's small responses are still behind the Rust servers: Hyper answers 1.07 to 1.13 times httpserver's rate at 16
connections, from 1.15 to 1.25 in the morning. Its large and streamed responses are still ahead: `/64k` at 1.33 times
Hyper's rate, `/stream` at 1.26. Single-connection rows moved by up to 26 % for httpserver (HTTP/1.1 `/small`: 22 785 to 28 625) and 18 % for Hyper
(HTTP/1.1 `/echo`: 23 658 to 19 354). Read them as noise. Memory is unchanged: 17 to 43 MiB, and 67 MiB for h2c `/stream` at
128 connections.

The fault runs read as before. No request failed for httpserver in any of the three runs, and its healthy p99 stayed
at 1.4 to 1.6 ms through crashes and handlers that spin. With handlers that never return, Hyper and Axum answered
nothing.
