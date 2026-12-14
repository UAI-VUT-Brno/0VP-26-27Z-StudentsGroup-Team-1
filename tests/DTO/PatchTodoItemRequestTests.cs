using UAI.ZeroVP.DTO;
using static UAI.ZeroVP.Tests.DTO.ValidationHelper;

namespace UAI.ZeroVP.Tests.DTO;

/// <summary>Validační pravidla požadavku na částečnou změnu úkolu (PATCH /api/todos/{id}).</summary>
public sealed class PatchTodoItemRequestTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Validate_IsCompletedSet_IsValid(bool isCompleted)
    {
        var request = new PatchTodoItemRequest { IsCompleted = isCompleted };

        Assert.Empty(Validate(request));
    }

    [Fact]
    public void Validate_MissingIsCompleted_FailsOnIsCompleted()
    {
        var request = new PatchTodoItemRequest();

        AssertSingleErrorFor(request, nameof(PatchTodoItemRequest.IsCompleted));
    }
}
