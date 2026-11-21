using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Unicode;
using DemoMerchantServer;
using Microsoft.Net.Http.Headers;
using Qasimha.Sdk;

const int MaxBodyBytes = 64 * 1024;

var env = (string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;

var port = int.TryParse(env("PORT"), out var p) ? p : 4300;
var storeOrigin = (env("STORE_ORIGIN") ?? "http://localhost:4200").TrimEnd('/');
var returnPath = env("RETURN_PATH") ?? "/checkout/return";
var cancelPath = env("CANCEL_PATH") ?? "/cart";
var appScheme = env("APP_RETURN_SCHEME") ?? "qasimhademo";

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, port));
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.UseUtcTimestamp = true;
    options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
});
builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Encoder = JavaScriptEncoder.Create(UnicodeRanges.All));

var app = builder.Build();
var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DemoMerchantServer");
var sdkLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Qasimha.Sdk");

var repoRoot = RepoRoot(app.Environment.ContentRootPath, AppContext.BaseDirectory);
var cataloguePath = env("DEMO_CATALOGUE") ?? Path.Combine(repoRoot ?? ".", "sdks", "demo-catalogue.json");
var widgetDist = env("WIDGET_DIST") ?? Path.Combine(repoRoot ?? ".", "widget", "dist");
var catalogue = Catalogue.Load(cataloguePath);

var mode = env("QASIMHA_API_KEY") is null ? "mock" : "live";
var mockUrl = (env("MOCK_QASIMHA_URL") ?? "http://localhost:4301").TrimEnd('/');
var publicKey = mode == "mock" ? "pk_test_mockdemo" : env("QASIMHA_PUBLISHABLE_KEY");
var apiBaseUrl = mode == "mock" ? mockUrl : env("QASIMHA_BASE_URL");

QasimhaClient NewClient(string language) => new(new QasimhaClientOptions
{
    ApiKey = mode == "mock" ? "sk_test_mockdemo" : env("QASIMHA_API_KEY"),
    BaseUrl = apiBaseUrl,
    PublishableKey = mode == "mock" ? null : publicKey,
    WebhookSecret = env("QASIMHA_WEBHOOK_SECRET"),
    Language = language,
    UserAgentSuffix = "web-demo-store/0.1.0",
    Logger = (level, message, fields) => Log.SdkCall(sdkLogger, level, message, fields),
});

// One client per language: Accept-Language decides the language of the hosted checkout and of API error messages.
using var arabic = NewClient("ar");
using var english = NewClient("en");

var merchantUrl = new MerchantUrl
{
    Success = storeOrigin + returnPath,
    Failure = storeOrigin + returnPath,
    Cancel = storeOrigin + cancelPath,
};

var appMerchantUrl = new MerchantUrl
{
    Success = $"{appScheme}://qasimha/return",
    Failure = $"{appScheme}://qasimha/return",
    Cancel = $"{appScheme}://qasimha/cancel",
};

app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        if (!context.Response.Headers.ContainsKey(HeaderNames.CacheControl))
        {
            context.Response.Headers.CacheControl = "no-store";
        }

        return Task.CompletedTask;
    });
    try
    {
        await next(context);
    }
    catch (Exception ex) when (!context.Response.HasStarted)
    {
        Log.RequestFailed(logger, context.Request.Path, ex.GetType().Name);
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await context.Response.WriteAsJsonAsync(new { error = "INTERNAL_ERROR" });
    }
});

app.MapGet("/api/qasimha/config", () =>
{
    var config = new Dictionary<string, object?>
    {
        ["publicKey"] = publicKey,
        ["language"] = "ar",
        ["presentation"] = "redirect",
        ["merchantUrl"] = new { success = merchantUrl.Success, failure = merchantUrl.Failure, cancel = merchantUrl.Cancel },
        ["widget"] = new { scriptUrl = "/api/qasimha/widget.js" },
    };
    if (apiBaseUrl is not null)
    {
        config["apiBaseUrl"] = apiBaseUrl;
    }

    return Results.Json(config);
});

app.MapGet("/api/demo/info", () => Results.Json(new { mode, backend = "dotnet" }));

app.MapGet("/api/products", () => Results.Json(new { products = catalogue.Products }));

app.MapPost("/api/checkout", async (HttpRequest request) =>
{
    var raw = await ReadBodyAsync(request);
    if (raw is null)
    {
        return Results.Json(new { error = "BODY_TOO_LARGE" }, statusCode: StatusCodes.Status413PayloadTooLarge);
    }

    JsonDocument document;
    try
    {
        document = JsonDocument.Parse(raw.Length == 0 ? "{}"u8.ToArray() : raw);
    }
    catch (JsonException)
    {
        return Results.Json(new { error = "INVALID_JSON", message = "Request body is not valid JSON" }, statusCode: StatusCodes.Status400BadRequest);
    }

    using (document)
    {
        var body = document.RootElement;
        var lang = Str(body, "language") == "en" ? "en" : "ar";
        var returnTo = Str(body, "client") == "app" ? appMerchantUrl : merchantUrl;
        if (!catalogue.TryPrice(Prop(body, "items"), out var basket, out var error))
        {
            return Results.Json(new { error = "INVALID_BASKET", message = error }, statusCode: StatusCodes.Status400BadRequest);
        }

        var customer = Prop(body, "customer");
        var firstName = Str(customer, "firstName") ?? string.Empty;
        var lastName = Str(customer, "lastName") ?? string.Empty;
        var phoneNumber = Str(customer, "phoneNumber") ?? string.Empty;
        var address = new Address
        {
            FirstName = firstName,
            LastName = lastName,
            Line1 = Str(customer, "line1") ?? "King Fahd Road",
            City = Str(customer, "city") ?? "Riyadh",
            CountryCode = "SA",
            PhoneNumber = phoneNumber,
        };
        var orderReferenceId = $"DEMO-{Base36(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())}-{RandomNumberGenerator.GetHexString(4)}";

        try
        {
            var session = await (lang == "en" ? english : arabic).Checkout.CreateSessionAsync(new CreateSessionRequest
            {
                OrderReferenceId = orderReferenceId,
                TotalAmount = basket.Total,
                ShippingAmount = basket.Shipping,
                Description = "Web SDK demo order",
                Items = basket.Lines.Select(line => new CheckoutItem
                {
                    ReferenceId = line.Product.Id,
                    Name = line.Product.Name(lang),
                    Type = ItemType.Physical,
                    Sku = line.Product.Sku,
                    Quantity = line.Quantity,
                    UnitPrice = line.Product.Price,
                    TotalAmount = line.TotalAmount,
                }).ToList(),
                Consumer = new Consumer { FirstName = firstName, LastName = lastName, PhoneNumber = phoneNumber, Email = Str(customer, "email") },
                ShippingAddress = address,
                BillingAddress = address,
                MerchantUrl = returnTo,
            });
            Log.CheckoutSessionCreated(logger, session.OrderId, orderReferenceId, basket.Total, mode);
            return Results.Json(
                new
                {
                    orderId = session.OrderId,
                    orderReferenceId,
                    paymentUrl = session.PaymentUrl,
                    merchantUrl = new { success = returnTo.Success, failure = returnTo.Failure, cancel = returnTo.Cancel },
                },
                statusCode: StatusCodes.Status201Created);
        }
        catch (QasimhaException ex)
        {
            Log.CheckoutSessionFailed(logger, ex.Code, ex.HttpStatus, ex.RequestId);
            return SdkError(ex);
        }
    }
});

app.MapGet("/api/orders/{id}", async (string id) =>
{
    if (!Guid.TryParseExact(id, "D", out _))
    {
        return Results.Json(new { error = "NOT_FOUND" }, statusCode: StatusCodes.Status404NotFound);
    }

    try
    {
        var order = await arabic.Orders.GetAsync(id);
        var paid = order.Status is OrderStatus.Confirmed or OrderStatus.FullyFulfilled or OrderStatus.PartiallyFulfilled;
        Log.OrderConfirmationRead(logger, id, order.Status);
        return Results.Json(new
        {
            id = order.Id,
            orderReferenceId = order.OrderReferenceId,
            status = order.Status,
            paid,
            totalAmount = order.TotalAmount,
            instalments = order.Instalments,
            createdAt = order.CreatedAt,
            confirmedAt = order.ConfirmedAt,
        });
    }
    catch (QasimhaException ex)
    {
        Log.OrderReadFailed(logger, ex.Code, ex.HttpStatus, ex.RequestId);
        return SdkError(ex);
    }
});

app.MapPost("/api/webhooks/qasimha", async (HttpRequest request) =>
{
    var raw = await ReadBodyAsync(request);
    if (raw is null)
    {
        return Results.Json(new { error = "BODY_TOO_LARGE" }, statusCode: StatusCodes.Status413PayloadTooLarge);
    }

    try
    {
        var evt = arabic.Webhooks.ConstructEvent(raw, name => request.Headers.TryGetValue(name, out var value) ? value.ToString() : null);
        Log.WebhookReceived(logger, evt.Id, evt.Type, evt.OrderId);
        return Results.Json(new { received = true });
    }
    catch (QasimhaException ex)
    {
        Log.WebhookRejected(logger, ex is WebhookSignatureException signature ? signature.ReasonCode : ex.Code ?? ex.GetType().Name);
        return Results.Json(new { error = "INVALID_SIGNATURE" }, statusCode: StatusCodes.Status400BadRequest);
    }
});

app.MapGet("/api/qasimha/widget.js", (HttpContext context) =>
{
    var bundle = Path.Combine(widgetDist, "qasimha-widget.js");
    if (!File.Exists(bundle))
    {
        return Results.Json(new { error = "WIDGET_NOT_BUILT", message = "Run npm --prefix widget ci && npm --prefix widget run build" }, statusCode: StatusCodes.Status404NotFound);
    }

    context.Response.Headers.CacheControl = "no-cache";
    return Results.File(Path.GetFullPath(bundle), "text/javascript; charset=utf-8");
});

app.MapGet("/api/qasimha/fonts/{file}", (string file, HttpContext context) =>
{
    var path = Path.Combine(widgetDist, "fonts", file);
    if (!FontName().IsMatch(file) || !File.Exists(path))
    {
        return Results.Json(new { error = "NOT_FOUND" }, statusCode: StatusCodes.Status404NotFound);
    }

    context.Response.Headers.CacheControl = "max-age=86400";
    return Results.File(Path.GetFullPath(path), "font/woff2");
});

app.MapFallback(() => Results.Json(new { error = "NOT_FOUND" }, statusCode: StatusCodes.Status404NotFound));

app.Lifetime.ApplicationStarted.Register(() =>
    Log.ServerStarted(logger, mode, arabic.BaseUrl.ToString(), arabic.MaskedKey, port, storeOrigin));

app.Run();

static IResult SdkError(QasimhaException ex) => Results.Json(
    new { error = ex.Code ?? "QASIMHA_ERROR", message = ex.Message, fields = ex.Errors, requestId = ex.RequestId },
    statusCode: ex is ConnectionException || ex.HttpStatus >= 500 ? StatusCodes.Status502BadGateway : StatusCodes.Status422UnprocessableEntity);

static async Task<byte[]?> ReadBodyAsync(HttpRequest request)
{
    using var buffer = new MemoryStream();
    var chunk = new byte[8192];
    int read;
    while ((read = await request.Body.ReadAsync(chunk)) > 0)
    {
        if (buffer.Length + read > MaxBodyBytes)
        {
            return null;
        }

        buffer.Write(chunk, 0, read);
    }

    return buffer.ToArray();
}

static JsonElement Prop(JsonElement element, string name) =>
    element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

static string? Str(JsonElement element, string name) =>
    Prop(element, name) is { ValueKind: JsonValueKind.String } value && value.GetString() is { Length: > 0 } text ? text : null;

static string Base36(long value)
{
    const string Digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    var text = new StringBuilder();
    do
    {
        text.Insert(0, Digits[(int)(value % 36)]);
        value /= 36;
    }
    while (value > 0);
    return text.ToString();
}

static string? RepoRoot(params string[] starts)
{
    foreach (var start in starts)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "sdks", "demo-catalogue.json")))
            {
                return dir.FullName;
            }
        }
    }

    return null;
}

internal static partial class Program
{
    [GeneratedRegex("^[A-Za-z-]+\\.woff2$")]
    private static partial Regex FontName();
}
