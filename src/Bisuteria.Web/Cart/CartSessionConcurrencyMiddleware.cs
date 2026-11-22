namespace Bisuteria.Web.Cart;

/// <summary>Serializa cambios de la misma sesión antes de que ASP.NET cargue su instantánea.</summary>
public sealed class CartSessionConcurrencyMiddleware(RequestDelegate next)
{
    // Memoria acotada; las colisiones solo hacen esperar a sesiones distintas.
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 256).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public async Task InvokeAsync(HttpContext context)
    {
        if (!HttpMethods.IsPost(context.Request.Method) ||
            !(context.Request.Path.StartsWithSegments("/Cart") || context.Request.Path.Equals("/Checkout", StringComparison.OrdinalIgnoreCase)))
        {
            await next(context);
            return;
        }

        var key = context.Request.Cookies["Bisuteria.Cart"]
            ?? context.Request.Cookies.FirstOrDefault(cookie => cookie.Key.StartsWith(".AspNetCore.Antiforgery.", StringComparison.Ordinal)).Value
            ?? context.Connection.RemoteIpAddress?.ToString() ?? "new-session";
        var gate = Gates[(uint)StringComparer.Ordinal.GetHashCode(key) % (uint)Gates.Length];
        await gate.WaitAsync(context.RequestAborted);
        try { await next(context); }
        finally { gate.Release(); }
    }
}
