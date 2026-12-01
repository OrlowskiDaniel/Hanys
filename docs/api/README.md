# Hanys public API

A read-only JSON API for the Hanys portfolio and homelab: live status, sanitized metrics, public services, projects and résumé. No key is needed.

| | |
|---|---|
| **Base path** | `/api/v1` on the site's own address |
| **Interactive reference** | `/api/docs` (Scalar), with request snippets for many languages |
| **OpenAPI 3.1** | served at `/api/openapi/v1.json`; the same document is committed as [`openapi-v1.json`](openapi-v1.json) |
| **Try it in a browser** | the site's **API** page (`/developers`) sends live requests and shows the answers |
| **Example requests** | [`src/Hanys.Web/Hanys.Web.http`](../../src/Hanys.Web/Hanys.Web.http): every endpoint and every error, runnable from Visual Studio, Rider or VS Code |

## Endpoints

Every endpoint is `GET`.

| Endpoint | Returns | Query |
|---|---|---|
| `/api/v1/status` | Overall status plus monitoring, services and GitHub sync summaries. Built from memory, so it's cheap to poll. | none |
| `/api/v1/metrics` | Current host and container metrics, sanitized like the live dashboard. Still 200 when Prometheus is down: `status` and `isStale` say so. | none |
| `/api/v1/services` | Every public node, with counts and an overall status | none |
| `/api/v1/services/{slug}` | One public service | none |
| `/api/v1/services/{slug}/history` | Status changes and availability in `[from, to)` | `from`, `to`: ISO 8601, UTC when no offset is given. 24 h by default, 30 days at most. |
| `/api/v1/projects` | Featured projects, in display order | none |
| `/api/v1/projects/{slug}` | One project | none |
| `/api/v1/repositories` | Public GitHub repositories, pinned first | none |
| `/api/v1/resume` | Profile, skills, experience, education and languages | none |

## Responses

Every success has the same envelope:

```json
{
  "data": { "...": "the resource" },
  "meta": { "apiVersion": "v1", "generatedAtUtc": "2026-12-01T20:35:17Z", "count": 4 }
}
```

`count` only appears on lists. New fields can be added to `v1` at any time, so ignore fields you don't know.

Every error is [RFC 9457 problem details](https://www.rfc-editor.org/rfc/rfc9457) (`application/problem+json`) with a stable `code` and a `traceId`:

```json
{
  "title": "The request is invalid.",
  "status": 400,
  "detail": "One or more validation errors occurred.",
  "code": "validation_failed",
  "errors": { "from": ["'yesterday' is not a valid date and time. Use ISO 8601, e.g. 2026-12-01T00:00:00Z."] },
  "traceId": "0HNQFTJV7Q1P2:00000001"
}
```

| Status | `code` | When |
|---|---|---|
| 400 | `validation_failed` | A bad value, a window that's too long, a parameter the endpoint doesn't take, a repeated or overlong parameter, an invalid slug. `errors` lists each problem by field. |
| 404 | `project.not_found`, `service_node.not_found`, `resume.not_found` | The resource doesn't exist. A private service looks exactly like a missing one. |
| 404 | `route_not_found` | No endpoint at this path |
| 404 | `api_version_unsupported` | For example `/api/v2/...`; `supportedVersions` lists the real ones |
| 405 | `method_not_allowed` | Anything but `GET`: the API is read-only |
| 429 | `rate_limited` | Too many requests; wait `Retry-After` seconds (also in `retryAfterSeconds`) |
| 500 | `internal_error` | Something failed on the server. No details are given; quote the `traceId`. |

## Limits

- **Rate limit:** 60 requests a minute per IP address, over everything under `/api`.
- **No CORS:** a browser page on another site can't call the API. Call it from a server, a script or the command line.
- **No caching:** responses are `Cache-Control: no-store`, so always fresh. `/status` is the cheap one to poll.

## Examples

**curl**

```sh
curl -s https://<site>/api/v1/services | jq -r '.data.services[] | "\(.name): \(.status)"'
```

**JavaScript** (Node.js 18+)

```js
const response = await fetch("https://<site>/api/v1/services");
const body = await response.json();
if (!response.ok) {
  throw new Error(`${body.code}: ${body.detail ?? body.title}`); // problem details
}
for (const service of body.data.services) {
  console.log(`${service.name}: ${service.status}`);
}
```

**C#**

```csharp
using System.Net.Http.Json;
using System.Text.Json;

using var http = new HttpClient();
var response = await http.GetAsync("https://<site>/api/v1/services");
var body = await response.Content.ReadFromJsonAsync<JsonElement>();
if (!response.IsSuccessStatusCode)
{
    throw new HttpRequestException($"{body.GetProperty("code")}: {body.GetProperty("title")}");
}

foreach (var service in body.GetProperty("data").GetProperty("services").EnumerateArray())
{
    Console.WriteLine($"{service.GetProperty("name")}: {service.GetProperty("status")}");
}
```

**PowerShell**

```powershell
(Invoke-RestMethod https://<site>/api/v1/services).data.services | Format-Table name, status, kind
```

**Waiting out a rate limit** (JavaScript)

```js
async function getJson(url) {
  for (;;) {
    const response = await fetch(url);
    if (response.status !== 429) return response.json();
    const seconds = Number(response.headers.get("Retry-After") ?? 10);
    await new Promise(resolve => setTimeout(resolve, seconds * 1000));
  }
}
```

## Versioning

The version is part of the path. A breaking change (removing or renaming a field, or changing what it means) goes in a new version that is served next to `v1`, and `v1` keeps working until it's retired. Every response lists the live versions in the `api-supported-versions` header.

## For contributors

[`openapi-v1.json`](openapi-v1.json) is checked by a test: if the API changes and the file doesn't, the test fails. That way every contract change shows up in the pull request. To accept a change, run the following and commit the updated file:

```powershell
$env:HANYS_UPDATE_OPENAPI = "1"; dotnet test --filter OpenApiSnapshot; Remove-Item Env:HANYS_UPDATE_OPENAPI
```
