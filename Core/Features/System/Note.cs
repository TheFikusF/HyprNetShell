namespace HyprNetShell.Core.Features.System;

internal sealed record Note(long Id, string Text, string[] Tags, bool IsPinned);

internal sealed record NoteTag(string Name, string Color);
