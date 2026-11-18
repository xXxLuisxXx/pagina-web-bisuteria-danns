using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Bisuteria.Web.Models;

namespace Bisuteria.Web.Filters;

public sealed class PersistenceExceptionFilter(ILogger<PersistenceExceptionFilter> logger) : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        var deadlock = IsDeadlock(context.Exception);
        if (!deadlock && context.Exception is not DbUpdateException) return;
        logger.LogWarning("No se pudo guardar una operación de {Controller}; tipo {ErrorType}",
            context.RouteData.Values["controller"], context.Exception.GetType().Name);
        if (deadlock)
        {
            context.Result = new ViewResult
            {
                ViewName = "~/Views/Shared/Error.cshtml",
                StatusCode = StatusCodes.Status409Conflict,
                ViewData = new Microsoft.AspNetCore.Mvc.ViewFeatures.ViewDataDictionary<ErrorViewModel>(
                    new Microsoft.AspNetCore.Mvc.ModelBinding.EmptyModelMetadataProvider(), context.ModelState)
                {
                    Model = new ErrorViewModel
                    {
                        StatusCode = StatusCodes.Status409Conflict,
                        UserMessage = "Otra operación coincidió con esta solicitud. Revisa si el cambio o pedido ya aparece y, si no se registró, vuelve a intentarlo."
                    }
                }
            };
            context.ExceptionHandled = true;
            return;
        }
        context.Result = new ContentResult
        {
            StatusCode = StatusCodes.Status409Conflict,
            ContentType = "text/plain; charset=utf-8",
            Content = context.Exception is DbUpdateConcurrencyException
                ? "Los datos cambiaron durante la edición. Recarga la página antes de guardar."
                : "No se pudo guardar. Comprueba que no haya datos duplicados y recarga la página."
        };
        context.ExceptionHandled = true;
    }

    private static bool IsDeadlock(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current is SqlException sql && sql.Errors.Cast<SqlError>().Any(error => error.Number == 1205))
                return true;
        return false;
    }
}
