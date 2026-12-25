#include "Settings.h"

#include <fstream>

namespace
{
    std::string trim(const std::string& text)
    {
        const char* whitespace = " \t";
        const auto first = text.find_first_not_of(whitespace);
        if (first == std::string::npos)
            return {};
        const auto last = text.find_last_not_of(whitespace);
        return text.substr(first, last - first + 1);
    }
}

const char* Settings::default_path()
{
    return "8ballpool_vision.cfg";
}

bool Settings::load(const std::string& path, Settings& out)
{
    std::ifstream in(path);
    if (!in.is_open())
        return true; // absent file is fine: use defaults

    std::string line;
    while (std::getline(in, line))
    {
        if (!line.empty() && line.back() == '\r')
            line.pop_back(); // tolerate CRLF

        const auto hash = line.find('#');
        if (hash != std::string::npos)
            line.erase(hash);

        const auto eq = line.find('=');
        if (eq == std::string::npos)
            continue;

        std::string key   = trim(line.substr(0, eq));
        std::string value = trim(line.substr(eq + 1));

        const bool on = (value == "1" || value == "true" || value == "on");
        if (key == "sound")
            out.sound = on;
        else if (key == "music")
            out.music = on;
        // unknown keys are ignored on purpose
    }
    return true;
}

bool Settings::save(const std::string& path, const Settings& in)
{
    std::ofstream out(path, std::ios::out | std::ios::trunc);
    if (!out.is_open())
        return false;

    out << "# 8 Ball Pool Vision Assistant settings\n";
    out << "sound=" << (in.sound ? 1 : 0) << "\n";
    out << "music=" << (in.music ? 1 : 0) << "\n";
    return out.good();
}
