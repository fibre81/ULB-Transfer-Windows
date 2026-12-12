namespace ULBTransfer.Core.Services;

public enum BackendErrorKind
{
    ConnectionFailed,
    AuthenticationFailed,
    NotFound,
    PermissionDenied,
    Cancelled,
    TransferFailed,
    OperationFailed,
    Unsupported
}

/// <summary>
/// Erreur typée levée par les backends de transfert (miroir de l'enum Swift BackendError).
/// </summary>
public class BackendException : Exception
{
    public BackendErrorKind Kind { get; }

    public BackendException(BackendErrorKind kind, string message) : base(message)
    {
        Kind = kind;
    }

    public BackendException(BackendErrorKind kind, string message, Exception innerException)
        : base(message, innerException)
    {
        Kind = kind;
    }

    public static BackendException ConnectionFailed(string message) => new(BackendErrorKind.ConnectionFailed, message);
    public static BackendException AuthenticationFailed(string message) => new(BackendErrorKind.AuthenticationFailed, message);
    public static BackendException NotFound(string message) => new(BackendErrorKind.NotFound, message);
    public static BackendException PermissionDenied(string message) => new(BackendErrorKind.PermissionDenied, message);
    public static BackendException Cancelled(string message) => new(BackendErrorKind.Cancelled, message);
    public static BackendException TransferFailed(string message) => new(BackendErrorKind.TransferFailed, message);
    public static BackendException OperationFailed(string message) => new(BackendErrorKind.OperationFailed, message);
    public static BackendException Unsupported(string message) => new(BackendErrorKind.Unsupported, message);
}
