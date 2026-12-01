//! Actix Web: the routes of conform.py's contract and tools/elixir_bench.py's faults, HTTP/1.1 and h2c with prior
//! knowledge on one port (the `http2` feature; `bind` detects h2c's preface), a worker per CPU it may run on (Actix's
//! default). A panic in a handler is left to Actix: no catch-panic middleware, as Actix's defaults.

use actix_web::web::{self, Bytes, PayloadConfig};
use actix_web::{App, HttpResponse, HttpServer};
use bench_common::{ECHO_LIMIT, MESSAGE, STREAM_PIECES, bodies};
use futures_util::stream;
use std::convert::Infallible;

async fn stream_route() -> HttpResponse {
    let piece = bodies().piece.clone();
    HttpResponse::Ok().streaming(stream::iter((0..STREAM_PIECES).map(move |_| Ok::<_, Infallible>(piece.clone()))))
}

#[actix_web::main]
async fn main() -> std::io::Result<()> {
    bodies();
    HttpServer::new(|| {
        let b = bodies();
        App::new()
            .app_data(PayloadConfig::new(ECHO_LIMIT))
            .route("/small", web::get().to(move || async move { HttpResponse::Ok().body(b.small.clone()) }))
            .route("/4k", web::get().to(move || async move { HttpResponse::Ok().body(b.four_k.clone()) }))
            .route("/64k", web::get().to(move || async move { HttpResponse::Ok().body(b.sixty_four_k.clone()) }))
            .route("/stream", web::get().to(stream_route))
            .route("/json", web::get().to(|| async { web::Json(MESSAGE) }))
            .route("/echo", web::post().to(|body: Bytes| async move { HttpResponse::Ok().body(body) }))
            .route("/crash", web::get().to(|| async { bench_common::crash("/crash").to_string() }))
            .route("/spin/{ms}", web::get().to(|ms: web::Path<u64>| async move { bench_common::spin(*ms) }))
            .route("/spin", web::get().to(|| async { bench_common::spin_forever() }))
    })
    .bind(bench_common::address())?
    .run()
    .await
}
