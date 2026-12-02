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
