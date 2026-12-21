-- Decode crashes found at start-up (spec §9.3): the library file name <sha256>.<ext> of bytes whose decode a crashed
-- process left a marker for (QuarantineStore). Imports and adoptions of those bytes store them without decoding.
CREATE TABLE quarantined (
  name     TEXT    PRIMARY KEY,
  found_at INTEGER NOT NULL
) STRICT;
