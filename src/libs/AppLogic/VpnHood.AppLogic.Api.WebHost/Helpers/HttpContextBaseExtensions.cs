using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using VpnHood.Net.Toolkit.Extensions;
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

        public async Task SendNoContent()
        {
            ctx.Response.StatusCode = (int)HttpStatusCode.NoContent;
            await ctx.Response.Send(ctx.Token).Vhc();
        }

        public Task SendNotFound()
        {
            ctx.Response.StatusCode = (int)HttpStatusCode.NotFound;
            return ctx.Response.Send(ctx.Token);
        }

        public async Task SendPlainText(string text, int statusCode = 200)
        {
            ctx.Response.StatusCode = statusCode;
            ctx.Response.ContentType = "text/plain";
            await ctx.Response.Send(text, ctx.Token).Vhc();
        }

        public async Task SendJson(object? data, int statusCode = 200)
        {
            if (data is null) {
                ctx.Response.StatusCode = (int)HttpStatusCode.NoContent;
                await ctx.Response.Send(ctx.Token).Vhc();
                return;
            }

            var json = JsonSerializer.Serialize(data, JsonOptions);
            ctx.Response.StatusCode = statusCode;
            ctx.Response.ContentType = "application/json";
            await ctx.Response.Send(json, ctx.Token).Vhc();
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