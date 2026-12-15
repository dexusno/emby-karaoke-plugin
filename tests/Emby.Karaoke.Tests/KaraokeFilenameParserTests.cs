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

        [Theory]
        [InlineData("Queen - Bohemian Rhapsody - SC8123-05.zip", "SC8123-05", "Queen", "Bohemian Rhapsody")]
        [InlineData("Green Day - Brain Stew - Jaded - SC8123-05.zip", "SC8123-05", "Green Day", "Brain Stew - Jaded")]
        [InlineData("Queen - Bohemian Rhapsody [SC8123-05].zip", "SC8123-05", "Queen", "Bohemian Rhapsody")]
        [InlineData("Queen - Bohemian Rhapsody (KV1234).mp4", "KV1234", "Queen", "Bohemian Rhapsody")]
        public void Parse_AutoDetect_HandlesTrailingDiscIdVariants(
            string fileName,
            string expectedDiscId,
            string expectedArtist,
            string expectedTitle)
        {
            var parsed = KaraokeFilenameParser.Parse(fileName);
            Assert.Equal(expectedDiscId, parsed.DiscId);
            Assert.Equal(expectedArtist, parsed.Artist);
            Assert.Equal(expectedTitle, parsed.Title);
        }

        [Theory]
        [InlineData(FilenameNamingConvention.DiscArtistTitle, "SC8123-05 - Queen - Bohemian Rhapsody.zip", "SC8123-05", "Queen", "Bohemian Rhapsody")]
        [InlineData(FilenameNamingConvention.ArtistTitleDisc, "Green Day - Brain Stew - Jaded - SC8123-05.zip", "SC8123-05", "Green Day", "Brain Stew - Jaded")]
        [InlineData(FilenameNamingConvention.ArtistTitle, "Blink-182 - All The Small Things.mp4", "", "Blink-182", "All The Small Things")]
        [InlineData(FilenameNamingConvention.TitleArtist, "Bohemian Rhapsody - Queen.zip", "", "Queen", "Bohemian Rhapsody")]
        [InlineData(FilenameNamingConvention.TitleArtistDisc, "Bohemian Rhapsody - Queen - SC8123-05.zip", "SC8123-05", "Queen", "Bohemian Rhapsody")]
        [InlineData(FilenameNamingConvention.DiscTitleArtist, "SC8123-05 - Bohemian Rhapsody - Queen.zip", "SC8123-05", "Queen", "Bohemian Rhapsody")]
        [InlineData(FilenameNamingConvention.ArtistTitleBracketDisc, "Queen - Bohemian Rhapsody [Sound Choice 8123].zip", "Sound Choice 8123", "Queen", "Bohemian Rhapsody")]
        [InlineData(FilenameNamingConvention.FolderArtistTitle, "/media/CDG/Hollies, The/SC8123-05 - Long Cool Woman.zip", "SC8123-05", "The Hollies", "Long Cool Woman")]
        [InlineData(FilenameNamingConvention.FolderArtistTitle, @"M:\CDG\Queen\Bohemian Rhapsody.mp4", "", "Queen", "Bohemian Rhapsody")]
        public void Parse_AllBuiltInPresets_ExtractExpectedFields(
            FilenameNamingConvention convention,
            string input,
            string expectedDiscId,
            string expectedArtist,
            string expectedTitle)
        {
            var parsed = KaraokeFilenameParser.Parse(input, new KaraokeFilenameParseOptions
            {
                Convention = convention,
                NormalizeLastNameFirst = true
            });

            Assert.Equal(expectedDiscId, parsed.DiscId);
            Assert.Equal(expectedArtist, parsed.Artist);
            Assert.Equal(expectedTitle, parsed.Title);
        }

        [Theory]
        [InlineData("{Artist} - {Title} ({DiscId})", "Blink-182 - All The Small Things (SC8123-05).zip", "SC8123-05", "Blink-182", "All The Small Things")]
        [InlineData("{DiscId}_{Artist}_{Title}", "SF001-05_Queen_Bohemian Rhapsody.zip", "SF001-05", "Queen", "Bohemian Rhapsody")]
        [InlineData("{Track}. {Artist} - {Title}", "05. Queen - Bohemian Rhapsody.mp4", "", "Queen", "Bohemian Rhapsody")]
        [InlineData("{DiscId} - {Track} - {Artist} - {Title}", "SC8123 - 05 - Queen - Bohemian Rhapsody.zip", "SC8123-05", "Queen", "Bohemian Rhapsody")]
        [InlineData("{Title} by {Artist} [{Ignore}]", "Bohemian Rhapsody by Queen [Karaoke].flv", "", "Queen", "Bohemian Rhapsody")]
        [InlineData("{Artist} - {Title} - {DiscId}", "Green Day - Brain Stew - Jaded - SC8123-05.zip", "SC8123-05", "Green Day", "Brain Stew - Jaded")]
        [InlineData("{Artist}/{Title}", "/archive/Beatles, The/Hey Jude.zip", "", "The Beatles", "Hey Jude")]
        [InlineData("{Folder}/{DiscId} - {Title}", @"M:\Karaoke\Queen\SC8123-05 - Somebody To Love.zip", "SC8123-05", "Queen", "Somebody To Love")]
        public void Parse_CustomTemplates_HandleDiverseArchiveConventions(
            string pattern,
            string input,
            string expectedDiscId,
            string expectedArtist,
            string expectedTitle)
        {
            Assert.Null(KaraokeFilenameParser.ValidateCustomPattern(pattern));

            var parsed = KaraokeFilenameParser.Parse(input, new KaraokeFilenameParseOptions
            {
                Convention = FilenameNamingConvention.CustomTemplate,
                CustomPattern = pattern,
                NormalizeLastNameFirst = true
            });

            Assert.Equal(expectedDiscId, parsed.DiscId);
            Assert.Equal(expectedArtist, parsed.Artist);
            Assert.Equal(expectedTitle, parsed.Title);
        }

        [Fact]
        public void Parse_ReplaceUnderscores_CleansArtistAndTitleWhilePreservingDiscId()
        {
            var parsed = KaraokeFilenameParser.Parse(
                "SF_001 - The_Beatles - Hey_Jude.zip",
                new KaraokeFilenameParseOptions
                {
                    Convention = FilenameNamingConvention.DiscArtistTitle,
                    ReplaceUnderscoresWithSpaces = true
                });

            Assert.Equal("SF_001", parsed.DiscId);
            Assert.Equal("The Beatles", parsed.Artist);
            Assert.Equal("Hey Jude", parsed.Title);
        }

        [Fact]
        public void Parse_FallbackToAutoDetect_RespectsToggleOnUnmatchedCustomPattern()
        {
            string unmatched = "Queen - Bohemian Rhapsody.zip";

            var withFallback = KaraokeFilenameParser.Parse(unmatched, new KaraokeFilenameParseOptions
            {
                Convention = FilenameNamingConvention.CustomTemplate,
                CustomPattern = "{Artist} - {Title} ({DiscId})",
                FallbackToAutoDetect = true
            });
            Assert.Equal("Queen", withFallback.Artist);
            Assert.Equal("Bohemian Rhapsody", withFallback.Title);

            var strict = KaraokeFilenameParser.Parse(unmatched, new KaraokeFilenameParseOptions
            {
                Convention = FilenameNamingConvention.CustomTemplate,
                CustomPattern = "{Artist} - {Title} ({DiscId})",
                FallbackToAutoDetect = false
            });
            Assert.Equal("Unknown Artist", strict.Artist);
            Assert.Equal("Queen - Bohemian Rhapsody", strict.Title);
        }

        [Fact]
        public void ValidateCustomPattern_RejectsInvalidTemplates()
        {
            Assert.NotNull(KaraokeFilenameParser.ValidateCustomPattern(""));
            Assert.NotNull(KaraokeFilenameParser.ValidateCustomPattern("no tokens here"));
            Assert.NotNull(KaraokeFilenameParser.ValidateCustomPattern("{Artist} - {UnknownToken}"));
            Assert.NotNull(KaraokeFilenameParser.ValidateCustomPattern("{Artist} - {DiscId}"));
            Assert.Null(KaraokeFilenameParser.ValidateCustomPattern("{Artist} - {Title}"));
        }
    }
}
