# Demo merchant server (.NET)

For the overall flow see [Getting started](../../../../docs/getting-started.md); for installing and
configuring the SDK in your own server see the [.NET SDK README](../../README.md).

The backend of the web demo stores, written with `Qasimha.Sdk` as an ASP.NET Core minimal API —
the part every merchant writes, and the only place the secret key lives. It implements the shared
contract in [`docs/demo-merchant-backend.md`](../../../../docs/demo-merchant-backend.md) exactly,
so the Angular and React demo stores run unchanged against it, the Node reference, or any other
SDK's backend.

It targets `net8.0` with `RollForward=LatestMajor`, like the SDK's tests: it builds with the .NET 8
SDK in CI and runs on a machine that only has the .NET 9 or 10 runtime.

## Run it in mock mode

No sandbox access needed. The mock Qasimha (API and hosted checkout page) is the Node one shared
by every demo backend; it only uses Node built-ins.

```bash
# from the repository root
npm --prefix widget ci && npm --prefix widget run build          # the widget bundle served at /api/qasimha/widget.js
node sdks/node/examples/demo-merchant-server/mock-qasimha.mjs    # mock Qasimha on :4301
dotnet run --project sdks/dotnet/examples/DemoMerchantServer     # this backend on 127.0.0.1:4300
```

With no `QASIMHA_API_KEY` the server uses `sk_test_mockdemo` / `pk_test_mockdemo` against
`MOCK_QASIMHA_URL` and reports `{"mode":"mock","backend":"dotnet"}` on `GET /api/demo/info`.

## Run it against the sandbox

```bash
QASIMHA_API_KEY=sk_test_… \
QASIMHA_PUBLISHABLE_KEY=pk_test_… \
QASIMHA_WEBHOOK_SECRET=whsec_… \
dotnet run --project sdks/dotnet/examples/DemoMerchantServer
```

| Variable | Default | |
|---|---|---|
| `QASIMHA_API_KEY` | — | `sk_test_…`. Unset → mock mode. |
| `QASIMHA_PUBLISHABLE_KEY` | — | `pk_test_…`, handed to the browser for the plan quotes. |
| `QASIMHA_BASE_URL` | per key prefix | API host override; also returned to the browser as `apiBaseUrl`. |
| `QASIMHA_WEBHOOK_SECRET` | — | `whsec_…` of your webhook endpoint. |
| `STORE_ORIGIN` | `http://localhost:4200` | Origin of the return URLs (`/checkout/return`, `/cart`). |
| `APP_RETURN_SCHEME` | `qasimhademo` | URL scheme of the mobile demo app, for `"client": "app"` checkouts. |
| `PORT` | `4300` | Listen port, bound to `127.0.0.1`. |
| `MOCK_QASIMHA_URL` | `http://localhost:4301` | The mock Qasimha, in mock mode. |
| `WIDGET_DIST` | `<repo>/widget/dist` | Where `qasimha-widget.js` and `fonts/*.woff2` are read from. |
| `DEMO_CATALOGUE` | `<repo>/sdks/demo-catalogue.json` | The shared catalogue, read at start-up. |

`<repo>` is found by walking up from the project (or the build output) to the folder that holds
`sdks/demo-catalogue.json`.

## Endpoints and the SDK calls behind them

| Endpoint | Does | SDK |
|---|---|---|
| `GET /api/qasimha/config` | Publishable key, language, presentation, return URLs, widget URL, `apiBaseUrl`. Never the secret key. | — |
| `GET /api/demo/info` | `{ mode, backend: "dotnet" }` | — |
| `GET /api/products` | The catalogue from `sdks/demo-catalogue.json`. | — |
| `POST /api/checkout` | Prices `{ items, customer, language, client? }` from the catalogue (`400 INVALID_BASKET` otherwise) and returns `201 { orderId, orderReferenceId, paymentUrl, merchantUrl }`. `client: "app"` returns to `{APP_RETURN_SCHEME}://qasimha/return` (success, failure) and `…/cancel` instead of the web store; `merchantUrl` echoes the set used. A body that is not JSON → `400 INVALID_JSON`; over 64 KiB → `413`. | `Checkout.CreateSessionAsync` |
| `GET /api/orders/{id}` | `{ id, orderReferenceId, status, paid, totalAmount, instalments, createdAt, confirmedAt }`; the store shows "paid" only from this. | `Orders.GetAsync` |
| `POST /api/webhooks/qasimha` | Verifies the raw request bytes → `200 { received: true }` or `400 INVALID_SIGNATURE`. | `Webhooks.ConstructEvent` |
| `GET /api/qasimha/widget.js`, `GET /api/qasimha/fonts/{name}.woff2` | The on-site widget bundle and its fonts (a CDN in production). | — |

There is one `QasimhaClient` per language (`ar`, `en`): the client's language is sent as
`Accept-Language`, which decides the language of the hosted checkout and of API error messages.
SDK errors map to `422` (API 4xx or a basket the SDK refused before sending) or `502` (5xx and
transport failures), with `{ error, message, fields, requestId }`.

JSON responses carry `Cache-Control: no-store`. Logs are one JSON line per event on the console
(`DEMO_MERCHANT_SERVER_STARTED`, `CHECKOUT_SESSION_CREATED`, `CHECKOUT_SESSION_FAILED`,
`ORDER_CONFIRMATION_READ`, `WEBHOOK_RECEIVED`, `WEBHOOK_REJECTED`) with the values as named
properties; they never contain a key (only `MaskedKey`) or customer data.

## Use it behind the demo store

Start the mock and this backend as above (port 4300), then run a web demo store; it proxies
`/api` to `:4300` and does not care which language the backend is written in:

```bash
cd web/angular && npx ng serve demo          # http://localhost:4200
cd web/angular && npx playwright test        # the store's end-to-end flows, reusing this backend
```

## Check it against the contract

```bash
QASIMHA_WEBHOOK_SECRET=whsec_test_0123456789abcdef dotnet run --project sdks/dotnet/examples/DemoMerchantServer
node tools/demo-backend-contract-test.mjs    # BACKEND_URL=http://127.0.0.1:<port> for another port
```
