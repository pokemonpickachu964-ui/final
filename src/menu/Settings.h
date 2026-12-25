#pragma once

#include <string>

// ---------------------------------------------------------------------------
// Settings — the project's first configuration mechanism.
//
// The repository previously had none (verified in the Phase 1 audit), so this
// adds a deliberately tiny one: a flat "key=value" text file.
//
//   sound=1
//   music=0
//
// Unknown keys and blank lines are ignored, so the file can grow later without
// breaking older builds. A missing or unreadable file is not an error: the
// defaults are simply used.
// ---------------------------------------------------------------------------

struct Settings
{
    bool sound = true;
    bool music = true;

    // Default config location, relative to the application binary.
    static const char* default_path();

    // Returns false only when the file existed but could not be parsed at all.
    // A missing file yields `out` left at its defaults and returns true.
    static bool load(const std::string& path, Settings& out);

    // Creates parent directories is *not* attempted: the writer fails cleanly
    // if the directory does not exist.
    static bool save(const std::string& path, const Settings& in);
};
