using Neo.Client;

namespace Neo.Client.Tests;

public class NeoClientTextTests
{
    [Fact]
    public void Finds_the_language_then_the_default_then_shows_the_key()
    {
        var texts = new NeoClientText();
        texts.AddJson("ko", "{ // 설명\n \"shop.title\": \"상점\", \"shop.bought\": \"{0} 을 {1}개 샀습니다\", }");
        texts.AddJson("en", "{ \"shop.title\": \"Shop\" }");

        Assert.Equal("구슬 을 3개 샀습니다", texts.Get("shop.bought", "구슬", 3));
        texts.Language = "en";
        Assert.Equal("Shop", texts.Get("shop.title"));
        Assert.Equal("구슬 을 3개 샀습니다", texts.Get("shop.bought", "구슬", 3));
        Assert.Equal("shop.none", texts.Get("shop.none"));
        Assert.Null(texts.Find("shop.none"));
        Assert.Equal(2, texts.Keys.Count);
    }
}
