using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace McpUi.Tools;

// The SDK replaces the message of an unexpected exception with a generic one. mcp-ui runs on the user's
// own computer and its errors hold nothing secret, so the AI gets the real message, which helps it recover.
internal static class ToolErrors
{
    public static void Register(IMcpRequestFilterBuilder filters)
    {
        filters.AddCallToolFilter(next => async (request, cancellationToken) =>
        {
            try
            {
                return await next(request, cancellationToken);
            }
            catch (Exception e) when (e is not McpException and not OperationCanceledException)
            {
                return new CallToolResult
                {
                    IsError = true,
                    Content = [new TextContentBlock { Text = $"{e.GetType().Name}: {e.Message}" }],
                };
            }
        });
    }
}
