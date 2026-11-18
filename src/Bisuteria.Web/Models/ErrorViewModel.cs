namespace Bisuteria.Web.Models;

public class ErrorViewModel
{
    public int StatusCode { get; set; } = 500;

    public string? RequestId { get; set; }

    public string? UserMessage { get; set; }

    public bool ShowRequestId => !string.IsNullOrEmpty(RequestId);
}
