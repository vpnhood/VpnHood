using System.Net.Sockets;
using VpnHood.Net.Toolkit.Exceptions;

namespace VpnHood.Net.Toolkit.ApiClients;

/// <summary>
/// Provides the means to send an exception from an API as an <see cref="ApiError"/>.
/// </summary>
public static class ExceptionExtensions
{
    /// <summary>Provides an exception's <see cref="ApiError"/>.</summary>
    /// <param name="ex">The exception.</param>
    extension(Exception ex)
    {
        /// <summary>
        /// Makes the exception's error: an <see cref="ApiException"/>'s own, or one with the exception's type, message,
        /// data and inner message. By a heuristic, a database's duplicate or missing row counts as
        /// <see cref="AlreadyExistsException"/> or <see cref="NotExistsException"/>; a socket error adds its code. A
        /// cancel that a timeout caused, as an <see cref="System.Net.Http.HttpClient"/>'s, counts as
        /// <see cref="TimeoutException"/>, as no one asked for it, with <see cref="ApiError.TimeoutCancelFlag"/> in its
        /// data.
        /// </summary>
        /// <returns>The error.</returns>
        public ApiError ToApiError()
        {
            // make sure ToApiError of ApiException is called first
            if (ex is ApiException apiException)
                return apiException.ToApiError();

            var exceptionType = ex.GetExceptionType();

            // set best message
            var message = ex.Message;
            if (string.IsNullOrWhiteSpace(message)) message = ex.InnerException?.Message;
            if (string.IsNullOrWhiteSpace(message)) message = exceptionType.FullName;

            // common properties
            var apiError = new ApiError {
                TypeName = exceptionType.Name,
                TypeFullName = exceptionType.FullName,
                Message = message ?? "",
                InnerMessage = string.IsNullOrWhiteSpace(ex.Message) ? null : ex.InnerException?.Message
            };

            // add some exception data
            if (ex is SocketException socketException)
                apiError.Data["SocketErrorCode"] = socketException.SocketErrorCode.ToString();

            // the cancel told apart from a TimeoutException thrown with a message of its own
            if (exceptionType == typeof(TimeoutException) && ex is OperationCanceledException)
                apiError.Data[ApiError.TimeoutCancelFlag] = "true";

            apiError.ImportData(ex.Data);
            return apiError;
        }

        private Type GetExceptionType()
        {
            if (AlreadyExistsException.Is(ex)) return typeof(AlreadyExistsException);
            if (NotExistsException.Is(ex)) return typeof(NotExistsException);

            // an HttpClient's timeout ends its request as a cancel: read as one, it would pass for the caller's own
            if (ex is OperationCanceledException { InnerException: TimeoutException }) return typeof(TimeoutException);

            return ex.GetType();
        }
    }
}