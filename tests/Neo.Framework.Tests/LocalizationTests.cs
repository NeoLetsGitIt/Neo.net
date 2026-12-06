using System.Globalization;
using Neo.Business.Validation;
using Neo.Core.Localization;
using Neo.Core.Results;

namespace Neo.Framework.Tests;

public class LocalizationTests
{
    private sealed class Model
    {
        public string Name { get; set; } = string.Empty;
    }

    private sealed class ModelValidator : ValidatorBase<Model>
    {
        protected override void Rules(ValidationContext<Model> v, Model x) => v.Required(x.Name).MaxLength(x.Name, 3);
    }

    private static T InCulture<T>(string culture, Func<T> action)
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        try
        {
            return action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void Framework_messages_follow_ui_culture()
    {
        Assert.Equal("인증이 필요합니다.", InCulture("ko-KR", () => Error.Unauthorized().Message));
        Assert.Equal("Authentication is required.", InCulture("en-US", () => Error.Unauthorized().Message));
    }

    [Fact]
    public void Unknown_culture_falls_back_to_default_and_missing_key_returns_key()
    {
        Assert.Equal("인증이 필요합니다.", InCulture("ja-JP", () => NeoText.Get("neo.error.unauthorized")));
        Assert.Equal("no.such.key", NeoText.Get("no.such.key"));
    }

    [Fact]
    public void Arguments_are_formatted_and_services_can_override()
    {
        Assert.Equal("Name must be at most 3 characters.", InCulture("en", () => NeoText.Get("neo.validation.max_length", "Name", 3)));

        NeoText.AddJson("en", """{ "tests.greeting": "Hi {0}" }""");
        Assert.Equal("Hi Neo", InCulture("en-GB", () => NeoText.Get("tests.greeting", "Neo"))); // en-GB → en
    }

    [Fact]
    public void Validator_default_messages_are_localized()
    {
        var ko = InCulture("ko", () => new ModelValidator().Validate(new Model()));
        var en = InCulture("en", () => new ModelValidator().Validate(new Model()));

        Assert.Equal("Name 은(는) 필수입니다.", ko.Errors["Name"][0]);
        Assert.Equal("Name is required.", en.Errors["Name"][0]);
        Assert.Equal("Some values are invalid.", InCulture("en", () => en.ToError().Message));
    }
}
