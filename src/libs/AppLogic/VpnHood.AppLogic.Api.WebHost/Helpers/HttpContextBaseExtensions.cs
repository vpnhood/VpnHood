using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using WatsonWebserver.Core;

namespace VpnHood.AppLogic.Api.WebHost.Helpers;

internal static class HttpContextBaseExtensions
{
    private static readonly JsonSerializerOptions JsonOptions = new()
        { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    extension(HttpContextBase ctx)
    {
        // Whether the requestor is another device. Loopback is the app itself; anything
        // else came over the LAN, whichever listener it hit. Unparsable counts as remote.
        public bool IsRemote()
        {
            return !IPAddress.TryParse(ctx.Request.Source.IpAddress, out var ipAddress) || !IPAddress.IsLoopback(ipAddress);
        }

        // The named cookie's value, or null. A request carries one Cookie header of "a=1; b=2"
        // pairs; the name is matched exactly, as browsers send it.
        public string? GetCookie(string name)
        {
            var header = ctx.Request.RetrieveHeaderValue("Cookie");
            if (string.IsNullOrEmpty(header))
                return null;

            foreach (var pair in header.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) {
                var separator = pair.IndexOf('=');
                if (separator > 0 && pair.AsSpan(0, separator).Equals(name, StringComparison.Ordinal))
                    return pair[(separator + 1)..];
            }

            return null;
        }

        public T? GetQueryParameter<T>(string key, T? defaultValue)
        {
            return ctx.Request.QuerystringExists(key)
                ? ctx.GetQueryParameter<T>(key)
                : defaultValue;
        }

        public T GetQueryParameter<T>(string key)
        {
            if (!ctx.Request.QuerystringExists(key))
                throw new ArgumentException($"Route parameter '{key}' is required.");

            var value = ctx.Request.RetrieveQueryValue(key);
            try {
                return ConvertString<T>(value) ??
                       throw new Exception($"The value of {key} should not be null.");
            }
            catch (Exception ex) {
                throw new ArgumentException($"Cannot convert '{value}' to {typeof(T)} for parameter '{key}'", ex);
            }
        }

        public T? GetRouteParameter<T>(string key, T? defaultValue)
        {
            var value = ctx.Request.Url.Parameters.Get(key);
            return value is null
                ? defaultValue
                : ctx.GetRouteParameter<T>(key);
        }

        public T GetRouteParameter<T>(string key)
        {
            var value = ctx.Request.Url.Parameters.Get(key);
            if (value is null)
                throw new ArgumentException($"Route parameter '{key}' is required.");

            try {
                return ConvertString<T>(value) ??
                       throw new Exception($"The value of {key} should not be null.");
            }
            catch (Exception ex) {
                throw new ArgumentException($"Cannot convert '{value}' to {typeof(T)} for parameter '{key}'", ex);
            }
        }

        public Task SendNoContent()
        {
            return ctx.SendStatus(HttpStatusCode.NoContent);
        }

        public Task SendNotFound()
        {
            return ctx.SendStatus(HttpStatusCode.NotFound);
        }

        // an answer without a body, as a redirect
        public Task SendStatus(HttpStatusCode statusCode)
        {
            ctx.Response.StatusCode = (int)statusCode;
            return WaitForSend(ctx, ctx.Response.Send(ctx.Token));
        }

        public Task SendPlainText(string text, int statusCode = 200)
        {
            ctx.Response.StatusCode = statusCode;
            ctx.Response.ContentType = "text/plain";
            return WaitForSend(ctx, ctx.Response.Send(text, ctx.Token));
        }

        public Task SendJson(object? data, int statusCode = 200)
        {
            if (data is null)
                return ctx.SendNoContent();

            var json = JsonSerializer.Serialize(data, JsonOptions);
            ctx.Response.StatusCode = statusCode;
            ctx.Response.ContentType = "application/json";
            return WaitForSend(ctx, ctx.Response.Send(json, ctx.Token));
        }

        public T ReadJson<T>()
        {
            try {
                var bytes = ctx.Request.DataAsBytes;
                if (bytes == null || bytes.Length == 0)
                    throw new InvalidOperationException($"Request body is empty for {typeof(T).Name}");

                // Determine encoding from Content-Type if available
                var encoding = Encoding.UTF8;
                var ct = ctx.Request.ContentType;
                if (!string.IsNullOrWhiteSpace(ct))
                    try {
                        var parts = ct.Split(';',
                            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                        var charsetPart = parts.FirstOrDefault(p =>
                            p.StartsWith("charset=", StringComparison.OrdinalIgnoreCase));
                        if (charsetPart != null) {
                            var charset = charsetPart["charset=".Length..];
                            encoding = Encoding.GetEncoding(charset);
                        }
                    }
                    catch {
                        // ignore invalid charset and default to UTF-8
                    }

                var body = encoding.GetString(bytes);

                var obj = JsonSerializer.Deserialize<T>(body, JsonOptions) ??
                          throw new InvalidOperationException(
                              $"Failed to deserialize JSON to {typeof(T).Name}. Body: {body}");

                return obj;
            }
            catch (JsonException ex) {
                throw new InvalidOperationException($"Invalid JSON for {typeof(T).Name}: {ex.Message}");
            }
            catch (Exception ex) {
                throw new InvalidOperationException($"Error reading JSON for {typeof(T).Name}: {ex.Message}", ex);
            }
        }
    }

    // Whoever asked may be gone before the answer, as a window whose person gave up a sign-in. The web server learns of it only as it
    // writes, and closes the connection itself: no failure of the app's.
    private static async Task WaitForSend(HttpContextBase ctx, Task send)
    {
        try {
            await send.Vhc();
        }
        catch (IOException ex) {
            VhLogger.Instance.LogDebug(ex, "The caller was gone before its answer. Path: {Path}", ctx.Request.Url.RawWithoutQuery);
        }
    }

    // a query value is machine text: read by no culture; a time without an offset is UTC, and none is
    // made local
    private static T? ConvertString<T>(string value)
    {
        var underlyingType = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);

        if (underlyingType == typeof(Guid))
            return (T)(object)Guid.Parse(value);

        if (underlyingType.IsEnum)
            return (T)Enum.Parse(underlyingType, value, true);

        if (underlyingType == typeof(bool))
            return (T)(object)bool.Parse(value);

        if (underlyingType == typeof(DateTime))
            return (T)(object)DateTime.Parse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

        if (underlyingType == typeof(DateTimeOffset))
            return (T)(object)DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

        if (underlyingType == typeof(TimeSpan))
            return (T)(object)TimeSpan.Parse(value, CultureInfo.InvariantCulture);

        // Use TypeConverter for complex conversions
        var converter = TypeDescriptor.GetConverter(underlyingType);
        if (converter.CanConvertFrom(typeof(string)))
            return (T?)converter.ConvertFromInvariantString(value);

        return (T)Convert.ChangeType(value, underlyingType, CultureInfo.InvariantCulture);
    }
}