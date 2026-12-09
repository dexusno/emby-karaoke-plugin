using Emby.Karaoke.Core.Parsing;
using Xunit;

namespace Emby.Karaoke.Tests
{
    public class KaraokeFilenameParserTests
    {
        [Theory]
        [InlineData("AH2000-05 - The Hollies - Long Cool Woman In A Black Dress.zip", "AH2000-05", "The Hollies", "Long Cool Woman In A Black Dress")]
        [InlineData("NORSKMPG-01 - Bjørn Eidsvåg - Skyfri Himmel.mpg", "NORSKMPG-01", "Bjørn Eidsvåg", "Skyfri Himmel")]
        [InlineData("VID01-01 - Baby Huey - Hard Times.mkv", "VID01-01", "Baby Huey", "Hard Times")]
        [InlineData("CCHM - Green Day - Brain Stew - Jaded.zip", "CCHM", "Green Day", "Brain Stew - Jaded")]
        [InlineData("CCHM - Ayreon - Phase 4 - Unification - Mirror of Dreams.zip", "CCHM", "Ayreon", "Phase 4 - Unification - Mirror of Dreams")]
        [InlineData("SFKK51-01_-_Pink_-_Raise_Your_Glass.zip", "SFKK51-01", "Pink", "Raise Your Glass")]
        [InlineData("SFKK51-02_-_Williams,_Robbie_-_Shame.zip", "SFKK51-02", "Robbie Williams", "Shame")]
        [InlineData("BC794-01 - Martin, Ricky - Maria.zip", "BC794-01", "Ricky Martin", "Maria")]
        [InlineData("CB30063-15 - Groban, Josh - You Are Loved (Don't Give Up).zip", "CB30063-15", "Josh Groban", "You Are Loved (Don't Give Up)")]
        [InlineData("AH2000-05 - Hollies, The - Long Cool Woman In A Black Dress.zip", "AH2000-05", "The Hollies", "Long Cool Woman In A Black Dress")]
        [InlineData("Michel Telo - Ai Se Eu Te Pego.zip.zip", "", "Michel Telo", "Ai Se Eu Te Pego")]
        [InlineData("CCHM - Metallica -.And Justice For All.zip", "CCHM", "Metallica", "And Justice For All")]
        public void Parse_HandlesArchiveConventionsAndEdgeCases(
            string fileName,
            string expectedDiscId,
            string expectedArtist,
            string expectedTitle)
        {
            var parsed = KaraokeFilenameParser.Parse(fileName, normalizeLastNameFirst: true);

            Assert.Equal(expectedDiscId, parsed.DiscId);
            Assert.Equal(expectedArtist, parsed.Artist);
            Assert.Equal(expectedTitle, parsed.Title);
        }

        [Theory]
        [InlineData("Earth, Wind & Fire", "Earth, Wind & Fire")]
        [InlineData("Crosby, Stills, Nash & Young", "Crosby, Stills, Nash & Young")]
        [InlineData("Peter, Paul and Mary", "Peter, Paul and Mary")]
        [InlineData("Hollies, The", "The Hollies")]
        [InlineData("Beatles, The", "The Beatles")]
        [InlineData("Martin, Ricky", "Ricky Martin")]
        public void NormalizeArtistName_PreservesBandCommasAndFlipsLastFirst(string input, string expected)
        {
            Assert.Equal(expected, KaraokeFilenameParser.NormalizeArtistName(input));
        }

        [Fact]
        public void Parse_RespectsNormalizeFlagWhenDisabled()
        {
            var parsed = KaraokeFilenameParser.Parse("BC794-01 - Martin, Ricky - Maria.zip", normalizeLastNameFirst: false);
            Assert.Equal("Martin, Ricky", parsed.Artist);
            Assert.Equal("Martin, Ricky", parsed.RawArtist);
        }
    }
}
