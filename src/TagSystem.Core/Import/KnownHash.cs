namespace TagSystem.Core.Import;

public enum HashAlgo { Sha256, Md5, Pixel }

public enum KnownHashStatus { InLibrary, Replaced, SamePixels, Deleted, Ignored }

public sealed record KnownHash(HashAlgo Algo, byte[] Hash, KnownHashStatus Status, long? FileId, long? ReplacedByFileId, ulong? PHash, bool DoNotReimport);
