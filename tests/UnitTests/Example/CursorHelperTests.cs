using ModularMonolith.Shared.Application.Pagination;

namespace ModularMonolith.UnitTests.Example;

public sealed class CursorHelperTests
{
    [Fact]
    public void Encode_Decode_RoundTrip_ReturnsOriginalValues()
    {
        // Arrange
        var createdAt = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        var id = Guid.NewGuid();

        // Act
        var encoded = CursorHelper.Encode(createdAt, id);
        var decoded = CursorHelper.Decode(encoded);

        // Assert
        decoded.Should().NotBeNull();
        decoded!.Value.CreatedAt.Should().Be(createdAt);
        decoded.Value.Id.Should().Be(id);
    }

    [Fact]
    public void Decode_WithNullCursor_ReturnsNull()
    {
        // Act
        var result = CursorHelper.Decode(null);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public void Decode_WithInvalidBase64_ReturnsNull()
    {
        // Act
        var result = CursorHelper.Decode("not-valid-base64!!!");

        // Assert
        result.Should().BeNull();
    }
}
