using System.Globalization;
using FastEndpoints;
using Xunit;

namespace ValueParserCulture;

public class ValueParserCultureTests
{
    [Fact]
    public void built_in_types_parse_with_the_invariant_culture_regardless_of_the_current_culture()
    {
        var original = CultureInfo.CurrentCulture;

        try
        {
            // '.' is the group separator in de-DE, so a culture-sensitive parse turns 1.5 into 15
            CultureInfo.CurrentCulture = new("de-DE");

            Parse(typeof(decimal), "1.5").ShouldBe(1.5m);
            Parse(typeof(double), "2.25").ShouldBe(2.25d);
            Parse(typeof(float?), "0.5").ShouldBe(0.5f);
            Parse(typeof(DateOnly), "03/04/2024").ShouldBe(new DateOnly(2024, 3, 4));
            Parse(typeof(bool), "true").ShouldBe(true);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void format_provider_overload_is_preferred_and_receives_the_invariant_culture()
        => Parse(typeof(ProviderProbe), "x").ShouldBe(new ProviderProbe("invariant"));

    static object? Parse(Type type, string input)
    {
        var res = type.ValueParser()(input);
        res.IsSuccess.ShouldBeTrue();

        return res.Value;
    }

    sealed record ProviderProbe(string Provider)
    {
        public static bool TryParse(string? input, out ProviderProbe result)
        {
            result = new("none");

            return true;
        }

        public static bool TryParse(string? input, IFormatProvider? provider, out ProviderProbe result)
        {
            result = new(ReferenceEquals(provider, CultureInfo.InvariantCulture) ? "invariant" : provider?.ToString() ?? "null");

            return true;
        }
    }
}
