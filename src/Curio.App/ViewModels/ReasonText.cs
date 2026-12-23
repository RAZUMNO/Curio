using System.Globalization;
using Curio.App.Resources;
using Curio.Core.Import;
using Curio.Core.Text;

namespace Curio.App.ViewModels;

/// <summary>An import's reason code (<see cref="ImportReasons"/>) as a sentence.</summary>
public static class ReasonText
{
    /// <summary>
    /// The sentence for <paramref name="reason"/>, followed by its detail (an exception's message) when it has one. Without a
    /// reason the sentence says how the import ended (<paramref name="kind"/>); an unknown code is named in a generic one.
    /// </summary>
    public static string For(string kind, string? reason)
    {
        if (ImportReasons.Code(reason) is not { } code)
        {
            return kind switch
            {
                nameof(ImportOutcomeKind.Failed) => Strings.ReasonKindFailed,
                nameof(ImportOutcomeKind.Skipped) => Strings.ReasonKindSkipped,
                nameof(ImportOutcomeKind.HeldForReview) => Strings.ReasonKindHeld,
                _ => Strings.ReasonKindOther,
            };
        }

        var sentence = code switch
        {
            ImportReasons.NearMatch => Strings.ReasonNearMatch,
            ImportReasons.PreviouslyDeleted => Strings.ReasonPreviouslyDeleted,
            ImportReasons.InTrash => Strings.ReasonInTrash,
            ImportReasons.AlreadyHeld => Strings.ReasonAlreadyHeld,
            ImportReasons.HoldGone => Strings.ReasonHoldGone,
            ImportReasons.Ignored => Strings.ReasonIgnored,
            ImportReasons.OriginalRemoved => Strings.ReasonOriginalRemoved,
            ImportReasons.Cancelled => Strings.ReasonCancelled,
            ImportReasons.SourceMissing => Strings.ReasonSourceMissing,
            ImportReasons.SourceChanged => Strings.ReasonSourceChanged,
            ImportReasons.AccessDenied => Strings.ReasonAccessDenied,
            ImportReasons.IoError => Strings.ReasonIoError,
            ImportReasons.CommitConflict => Strings.ReasonCommitConflict,
            ImportReasons.StoredMovePending => Strings.ReasonStoredMovePending,
            ImportReasons.Error => Strings.ReasonError,
            ImportReasons.NoOutcome => Strings.ReasonNoOutcome,
            _ => string.Format(CultureInfo.CurrentCulture, Strings.ReasonUnknown, code),
        };

        return ImportReasons.Detail(reason) is { Length: > 0 } detail
            // An exception's message can quote a file name from elsewhere.
            ? string.Format(CultureInfo.CurrentCulture, Strings.ReasonWithDetail, sentence, DisplayText.SanitizeName(detail))
            : sentence;
    }
}
