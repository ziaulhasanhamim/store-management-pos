using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public interface IDraftClient
{
    Task<string> OwnerAsync();
    Task<EditorDraftDocument?> ReadAsync(string kind);
    Task<EditorDraftDocument> SaveAsync(string kind, EditorDraftInput input);
}
