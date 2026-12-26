using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;

namespace Neo.Ai;

/// <summary>모델에 한 번 묻는 일. 테스트나 다른 회사 모델은 이 인터페이스를 바꿔 등록한다.</summary>
public interface IAiModelClient
{
    /// <summary>
    /// 답을 끝까지 받지 못했으면(거절 · 길이 초과) Text 가 null 이다 — 요금은 나갔으므로 토큰 수는 돌려준다.
    /// 요금 없이 거절된 요청은 <see cref="AiRejectedException"/>, 그 밖의 예외는 요금이 나갔을 수도 있는 실패다.
    /// </summary>
    Task<AiModelAnswer> AskAsync(AiOptions options, AiModelOptions model, AiRequest request, CancellationToken cancellationToken);
}

public sealed record AiModelAnswer(string? Text, long InputTokens, long OutputTokens);

/// <summary>서버가 요청을 받지 않았다 (요금 없음). 메시지에 키나 내용을 넣지 않는다.</summary>
public sealed class AiRejectedException(string message) : Exception(message);

internal sealed class ClaudeModelClient : IAiModelClient
{
    public async Task<AiModelAnswer> AskAsync(AiOptions options, AiModelOptions model, AiRequest request, CancellationToken cancellationToken)
    {
        IAnthropicClient client = new AnthropicClient { ApiKey = options.ApiKey, Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds), MaxRetries = 1 };
        if (!string.IsNullOrEmpty(options.BaseUrl)) client = client.WithOptions(c => c with { BaseUrl = options.BaseUrl });

        var content = new List<ContentBlockParam>();
        if (request.Image is { } image)
            content.Add(new ImageBlockParam { Source = new Base64ImageSource { Data = Convert.ToBase64String(image.Data.Span), MediaType = image.MediaType } });
        content.Add(new TextBlockParam { Text = request.Prompt });

        var parameters = new MessageCreateParams
        {
            Model = model.Id,
            MaxTokens = model.MaxTokens,
            OutputConfig = request.JsonSchema is null
                ? new OutputConfig { Effort = Effort.Medium }
                : new OutputConfig
                {
                    Effort = Effort.Medium,
                    Format = new JsonOutputFormat { Schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(request.JsonSchema)! },
                },
            Messages = [new UserMessageParam { Content = content }],
        };
        if (request.System is not null) parameters = parameters with { System = request.System };

        try
        {
            var message = await client.Messages.Create(parameters, cancellationToken).ConfigureAwait(false);
            var text = message.StopReason == "end_turn" ? string.Concat(message.Content.Select(b => b.Value).OfType<TextBlock>().Select(b => b.Text)) : null;
            return new AiModelAnswer(string.IsNullOrEmpty(text) ? null : text, message.Usage.InputTokens, message.Usage.OutputTokens);
        }
        catch (AnthropicApiException e)
        {
            throw new AiRejectedException($"{e.GetType().Name} {(int)e.StatusCode}");
        }
    }
}
