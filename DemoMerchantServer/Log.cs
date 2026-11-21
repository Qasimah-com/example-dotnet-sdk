using Qasimha.Sdk;

namespace DemoMerchantServer;

internal static partial class Log
{
    [LoggerMessage(1, LogLevel.Information, "DEMO_MERCHANT_SERVER_STARTED mode={Mode} api={Api} key={Key} port={Port} storeOrigin={StoreOrigin}")]
    public static partial void ServerStarted(ILogger logger, string mode, string api, string key, int port, string storeOrigin);

    [LoggerMessage(2, LogLevel.Information, "CHECKOUT_SESSION_CREATED orderId={OrderId} orderReferenceId={OrderReferenceId} total={Total} mode={Mode}")]
    public static partial void CheckoutSessionCreated(ILogger logger, string orderId, string orderReferenceId, decimal total, string mode);

    [LoggerMessage(3, LogLevel.Warning, "CHECKOUT_SESSION_FAILED code={Code} httpStatus={HttpStatus} requestId={RequestId}")]
    public static partial void CheckoutSessionFailed(ILogger logger, string? code, int? httpStatus, string? requestId);

    [LoggerMessage(4, LogLevel.Information, "ORDER_CONFIRMATION_READ orderId={OrderId} status={Status}")]
    public static partial void OrderConfirmationRead(ILogger logger, string orderId, string? status);

    [LoggerMessage(5, LogLevel.Warning, "ORDER_READ_FAILED code={Code} httpStatus={HttpStatus} requestId={RequestId}")]
    public static partial void OrderReadFailed(ILogger logger, string? code, int? httpStatus, string? requestId);

    [LoggerMessage(6, LogLevel.Information, "WEBHOOK_RECEIVED eventId={EventId} type={Type} orderId={OrderId}")]
    public static partial void WebhookReceived(ILogger logger, string eventId, string type, string? orderId);

    [LoggerMessage(7, LogLevel.Warning, "WEBHOOK_REJECTED reason={Reason}")]
    public static partial void WebhookRejected(ILogger logger, string reason);

    [LoggerMessage(8, LogLevel.Error, "REQUEST_FAILED path={Path} error={ErrorType}")]
    public static partial void RequestFailed(ILogger logger, string path, string errorType);

    public static void SdkCall(ILogger logger, QasimhaLogLevel level, string message, IReadOnlyDictionary<string, object?> fields)
    {
        var logLevel = level switch
        {
            QasimhaLogLevel.Debug => LogLevel.Debug,
            QasimhaLogLevel.Info => LogLevel.Information,
            QasimhaLogLevel.Warn => LogLevel.Warning,
            _ => LogLevel.Error,
        };
        if (logger.IsEnabled(logLevel))
        {
            var formatted = string.Join(' ', fields.Select(field => $"{field.Key}={field.Value}"));
            Sdk(logger, logLevel, message, formatted);
        }
    }

    [LoggerMessage(EventId = 9, Message = "SDK {SdkMessage} {SdkFields}")]
    private static partial void Sdk(ILogger logger, LogLevel level, string sdkMessage, string sdkFields);
}
