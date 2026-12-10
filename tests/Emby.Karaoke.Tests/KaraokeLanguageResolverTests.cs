using Emby.Karaoke.Core.Models;
using Emby.Karaoke.Core.Parsing;
using Xunit;

namespace Emby.Karaoke.Tests
{
    public class KaraokeLanguageResolverTests
    {
        [Theory]
        [InlineData("Skandinavisk/NORSK01/NORSK01-01 - Postgirobygget - Idyll.zip", "NORSK01-01", "Postgirobygget", "Idyll", "Norwegian")]
        [InlineData("Skandinavisk/Mpg/NORSKMPG-01 - Bjørn Eidsvåg - Skyfri Himmel.mpg", "NORSKMPG-01", "Bjørn Eidsvåg", "Skyfri Himmel", "Norwegian")]
        [InlineData("Skandinavisk/Svensk/SVENSK01/SVENSK01-11 - Docenterna - Solglasögon.zip", "SVENSK01-11", "Docenterna", "Solglasögon", "Swedish")]
        [InlineData("Skandinavisk/Svensk/VIDEO/SVENSKV1-02 - Gyllene Tider - Leva Livet.avi", "SVENSKV1-02", "Gyllene Tider", "Leva Livet", "Swedish")]
        [InlineData("International/Danish/DK01-02 - Kim Larsen - Midt Om Natten.zip", "DK01-02", "Kim Larsen", "Midt Om Natten", "Danish")]
        [InlineData("Spanish/ESP01-05 - Luis Fonsi - Despacito.zip", "ESP01-05", "Luis Fonsi", "Despacito", "Spanish")]
        [InlineData("Deutsch/DE01-01 - Nena - 99 Luftballons.zip", "DE01-01", "Nena", "99 Luftballons", "German")]
        [InlineData("Misc/CUSTOM01 - Artist - Song [NO].zip", "CUSTOM01", "Artist", "Song", "Norwegian")]
        [InlineData("Misc/CUSTOM02 - Bjørn Eidsvåg - Skyfri Himmel.zip", "CUSTOM02", "Bjørn Eidsvåg", "Skyfri Himmel", "Norwegian")]
        [InlineData("Misc/CUSTOM03 - Carola - Fångad Av En Stormvind.zip", "CUSTOM03", "Carola", "Fångad Av En Stormvind", "Swedish")]
        [InlineData("Misc/CUSTOM04 - Rammstein - Du Hast Über Alles.zip", "CUSTOM04", "Rammstein", "Du Hast Über Alles", "German")]
        [InlineData("Misc/CUSTOM05 - Shakira - Corazón Sin Vida.zip", "CUSTOM05", "Shakira", "Corazón Sin Vida", "Spanish")]
        [InlineData("Main/Sound Choice/SC8501/SC8501-01 - Queen - Bohemian Rhapsody.zip", "SC8501-01", "Queen", "Bohemian Rhapsody", "English")]
        public void Resolve_DetectsLanguagesUniversallyAcrossFoldersPrefixesBracketsAndDiacritics(
            string relPath,
            string discId,
            string artist,
            string title,
            string expectedLanguage)
        {
            var track = new KaraokeTrack
            {
                RelativePath = relPath,
                SourcePath = "/archive/" + relPath,
                DiscId = discId,
                Artist = artist,
                Title = title
            };

            string resolved = KaraokeLanguageResolver.Resolve(track, "English");
            Assert.Equal(expectedLanguage, resolved);
        }

        [Fact]
        public void Resolve_RespectsCustomDefaultLanguage()
        {
            var track = new KaraokeTrack
            {
                RelativePath = "Main/Track01 - Artist - Title.zip",
                SourcePath = "/archive/Main/Track01 - Artist - Title.zip",
                DiscId = "TR01",
                Artist = "Artist",
                Title = "Title"
            };

            Assert.Equal("German", KaraokeLanguageResolver.Resolve(track, "German"));
            Assert.Equal(string.Empty, KaraokeLanguageResolver.Resolve(track, ""));
        }
    }
}
