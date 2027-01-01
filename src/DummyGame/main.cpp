// A fake single-player game used as the target for SoloMod integration tests.
// Reads one command per line from stdin and answers with one JSON line on stdout.
#include "window.h"

#include <windows.h>

#include <atomic>
#include <cinttypes>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <iostream>
#include <sstream>
#include <string>
#include <thread>
#include <vector>

struct Stats
{
    std::uint8_t reserved[0x20];
    float hp;
    std::int32_t gold;
    double stamina;
    std::int64_t xp;
    std::uint8_t level;
};

struct Player
{
    std::uint8_t reserved[0x48];
    Stats* stats;
};

struct World
{
    std::uint8_t reserved[0x10];
    Player* player;
};

static_assert(offsetof(World, player) == 0x10);
static_assert(offsetof(Player, stats) == 0x48);
static_assert(offsetof(Stats, hp) == 0x20);
static_assert(offsetof(Stats, gold) == 0x24);
static_assert(offsetof(Stats, stamina) == 0x28);
static_assert(offsetof(Stats, xp) == 0x30);
static_assert(offsetof(Stats, level) == 0x38);

// Fixed machine code, so AOB patterns do not depend on the compiler.
#pragma section(".stub", read, execute)

// movss xmm0,[rcx+20h] / subss xmm0,xmm1 / movss [rcx+20h],xmm0 / ret
extern "C" __declspec(allocate(".stub")) const std::uint8_t kDamageStub[] = {
    0xF3, 0x0F, 0x10, 0x41, 0x20, 0xF3, 0x0F, 0x5C, 0xC1, 0xF3, 0x0F, 0x11, 0x41, 0x20, 0xC3};

// mov rax,BAADF00DDEADBEEFh / ret
extern "C" __declspec(allocate(".stub")) const std::uint8_t kDuplicateStubA[] = {
    0x48, 0xB8, 0xEF, 0xBE, 0xAD, 0xDE, 0x0D, 0xF0, 0xAD, 0xBA, 0xC3};
extern "C" __declspec(allocate(".stub")) const std::uint8_t kDuplicateStubB[] = {
    0x48, 0xB8, 0xEF, 0xBE, 0xAD, 0xDE, 0x0D, 0xF0, 0xAD, 0xBA, 0xC3};

using DamageFunction = void (*)(Stats*, float);

extern "C" World* volatile g_world; // Also used by stub.asm.
World* volatile g_world = nullptr;
std::atomic<bool> g_hammering{false};
std::atomic<std::int64_t> g_hammer_count{0};
std::atomic<bool> g_churning{false};

static void ApplyDamage(Stats* stats, float amount)
{
    reinterpret_cast<DamageFunction>(reinterpret_cast<std::uintptr_t>(&kDamageStub[0]))(stats, amount);
}

static Player* NewPlayer()
{
    auto* stats = new Stats{};
    stats->hp = 100.0f;
    stats->gold = 500;
    stats->stamina = 50.0;
    stats->xp = 1000;
    stats->level = 1;

    auto* player = new Player{};
    player->stats = stats;
    return player;
}

static void DeletePlayer(Player* player)
{
    delete player->stats;
    delete player;
}

static void Load()
{
    if (g_world == nullptr)
    {
        auto* world = new World{};
        world->player = NewPlayer();
        g_world = world;
    }
}

static void Unload()
{
    World* world = g_world;
    if (world != nullptr)
    {
        g_world = nullptr;
        DeletePlayer(world->player);
        delete world;
    }
}

static void Respawn()
{
    // Allocate before freeing so the new object can never reuse the old address.
    Player* old = g_world->player;
    g_world->player = NewPlayer();
    DeletePlayer(old);
}

// Runs the damage code constantly on its own object, so patching is tested on live code.
static void Hammer()
{
    Stats own{};
    while (g_hammering)
    {
        ApplyDamage(&own, 0.0f);
        ++g_hammer_count;
    }
}

// Starts and ends threads constantly, so suspending them is tested on threads that are just ending.
static void Churn()
{
    while (g_churning)
    {
        std::thread([] {}).join();
    }
}

static std::uintptr_t ModuleBase()
{
    return reinterpret_cast<std::uintptr_t>(GetModuleHandleW(nullptr));
}

static std::uintptr_t Rva(const volatile void* address)
{
    return reinterpret_cast<std::uintptr_t>(address) - ModuleBase();
}

static void ReplyError(const char* message)
{
    std::printf("{\"error\":\"%s\"}\n", message);
}

static void ReplyInfo()
{
    std::printf(
        "{\"pid\":%lu,\"module_base\":\"0x%" PRIxPTR "\",\"world_rva\":\"0x%" PRIxPTR "\",\"damage_rva\":\"0x%" PRIxPTR
        "\",\"duplicate_rvas\":[\"0x%" PRIxPTR "\",\"0x%" PRIxPTR "\"]}\n",
        GetCurrentProcessId(), ModuleBase(), Rva(&g_world), Rva(kDamageStub), Rva(kDuplicateStubA),
        Rva(kDuplicateStubB));
}

static void ReplyStatus()
{
    World* world = g_world;
    const WindowStatus window = GetWindowStatus();
    const Stats empty{};
    const Stats* stats = world != nullptr ? world->player->stats : &empty;
    std::printf(
        "{\"loaded\":%s,\"hp\":%.9g,\"gold\":%" PRId32 ",\"stamina\":%.17g,\"xp\":%" PRId64
        ",\"level\":%u,\"stats_address\":\"0x%" PRIxPTR "\",\"hammer_count\":%" PRId64
        ",\"fullscreen\":%s,\"key_count\":%" PRId64 ",\"last_key\":%u}\n",
        world != nullptr ? "true" : "false", stats->hp, stats->gold, stats->stamina, stats->xp,
        static_cast<unsigned>(stats->level), world != nullptr ? reinterpret_cast<std::uintptr_t>(stats) : 0,
        g_hammer_count.load(), window.fullscreen ? "true" : "false", window.key_count, window.last_key);
}

int main()
{
    std::thread hammer;
    std::vector<std::thread> churners;
    Load();

    std::string line;
    while (std::getline(std::cin, line))
    {
        std::istringstream input(line);
        std::string command;
        input >> command;

        bool ok = true;
        if (command == "exit")
        {
            break;
        }
        else if (command == "info")
        {
            ReplyInfo();
            std::fflush(stdout);
            continue;
        }
        else if (command == "damage")
        {
            float amount = 0;
            ok = static_cast<bool>(input >> amount) && g_world != nullptr;
            if (ok)
            {
                ApplyDamage(g_world->player->stats, amount);
            }
        }
        else if (command == "spend")
        {
            std::int32_t amount = 0;
            ok = static_cast<bool>(input >> amount) && g_world != nullptr;
            if (ok)
            {
                g_world->player->stats->gold -= amount;
            }
        }
        else if (command == "respawn")
        {
            ok = g_world != nullptr;
            if (ok)
            {
                Respawn();
            }
        }
        else if (command == "unload")
        {
            Unload();
        }
        else if (command == "load")
        {
            Load();
        }
        else if (command == "hammer")
        {
            std::string action;
            input >> action;
            if (action == "start" && !hammer.joinable())
            {
                g_hammering = true;
                hammer = std::thread(Hammer);
            }
            else if (action == "stop" && hammer.joinable())
            {
                g_hammering = false;
                hammer.join();
            }
            else
            {
                ok = false;
            }
        }
        else if (command == "window")
        {
            std::string action;
            input >> action;
            unsigned long process_id = 0;
            if (action == "close")
            {
                CloseGameWindow();
            }
            else if (action == "show")
            {
                ok = static_cast<bool>(input >> process_id) && ShowGameWindow(process_id);
            }
            else
            {
                ok = (action == "borderless" || action == "fullscreen") &&
                     OpenGameWindow(action == "fullscreen" ? WindowMode::Fullscreen : WindowMode::Borderless);
            }
        }
        else if (command == "churn")
        {
            ok = churners.empty();
            g_churning = true;
            for (int i = 0; ok && i < 4; ++i)
            {
                churners.emplace_back(Churn);
            }
        }
        else
        {
            ok = command == "status";
        }

        if (ok)
        {
            ReplyStatus();
        }
        else
        {
            ReplyError("invalid command or state");
        }

        std::fflush(stdout);
    }

    g_hammering = false;
    if (hammer.joinable())
    {
        hammer.join();
    }

    g_churning = false;
    for (std::thread& churner : churners)
    {
        churner.join();
    }

    CloseGameWindow();
    Unload();
    return 0;
}
