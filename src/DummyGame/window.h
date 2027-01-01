// A window that covers the screen like a game does, for the hotkey tests. Escape closes it.
#pragma once

#include <cstdint>

enum class WindowMode
{
    Borderless,
    Fullscreen, // Exclusive fullscreen through Direct3D 11, as soon as the window is in front.
};

struct WindowStatus
{
    bool fullscreen;
    std::int64_t key_count; // Keys that reached the window, without repeats.
    std::uint32_t last_key;
};

// Returns after the window is visible. False when one is open already or it could not be created.
bool OpenGameWindow(WindowMode mode);

// Returns after the window is gone.
void CloseGameWindow();

// Brings the window of another DummyGame to the front. Windows allows this only while this process is in front.
bool ShowGameWindow(unsigned long process_id);

WindowStatus GetWindowStatus();
