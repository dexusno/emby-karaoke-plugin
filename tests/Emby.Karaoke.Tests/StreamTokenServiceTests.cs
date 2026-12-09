using Emby.Karaoke.Core.Security;
using Xunit;

namespace Emby.Karaoke.Tests
{
    public class StreamTokenServiceTests
    {
        [Fact]
        public void TokenValidation_SucceedsForMatchingSecretAndTrack_AndRejectsTampering()
        {
            string secret = StreamTokenService.GenerateNewSecret();
            Assert.Equal(64, secret.Length);

            string token = StreamTokenService.ComputeToken(secret, "abc123def456");
            Assert.True(StreamTokenService.ValidateToken(secret, "abc123def456", token));
            Assert.True(StreamTokenService.ValidateToken(secret, "ABC123DEF456", token.ToUpperInvariant()));

            Assert.False(StreamTokenService.ValidateToken(secret, "different_track", token));
            Assert.False(StreamTokenService.ValidateToken("wrong-secret", "abc123def456", token));
            Assert.False(StreamTokenService.ValidateToken(secret, "abc123def456", ""));
        }
    }
}
