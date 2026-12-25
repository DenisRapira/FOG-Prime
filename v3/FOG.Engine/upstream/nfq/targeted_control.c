#include "targeted_control.h"

#ifdef __CYGWIN__
#include "../../targeted-recovery/policy.h"
#include <fcntl.h>
#include <io.h>
#include <stdio.h>
#include <string.h>
#include <windows.h>
#include <unistd.h>
#include "targeted_runtime.h"

enum { FRAME_SIZE = 24, MAX_REQUESTS = 64 };
enum { STATUS = 1, STAGE = 2, COMMIT = 3, ROLLBACK = 4, QUIT = 5, REVOKE = 6 };
enum { OK = 0, REJECTED = 1, BAD_REQUEST = 2 };

static uint64_t read_le(const unsigned char *p, size_t n)
{
    uint64_t result = 0;
    for (size_t i = 0; i < n; ++i) result |= (uint64_t)p[i] << (8 * i);
    return result;
}

static void write_le(unsigned char *p, uint64_t value, size_t n)
{
    for (size_t i = 0; i < n; ++i) { p[i] = (unsigned char)value; value >>= 8; }
}

int fog_targeted_control_check(void)
{
    unsigned char req[FRAME_SIZE], rep[FRAME_SIZE];
    uint32_t previous = 0;
    tr_policy policy;
    if (GetFileType(GetStdHandle(STD_INPUT_HANDLE)) != FILE_TYPE_PIPE ||
        GetFileType(GetStdHandle(STD_OUTPUT_HANDLE)) != FILE_TYPE_PIPE ||
        setmode(fileno(stdin), O_BINARY) < 0 || setmode(fileno(stdout), O_BINARY) < 0)
        return 2;
    if (!fog_targeted_init()) return 2;
    tr_init(&policy);
    for (unsigned i = 0; i < MAX_REQUESTS; ++i)
    {
        size_t n = fread(req, 1, sizeof(req), stdin);
        if (!n && feof(stdin)) return 0;
        if (n != sizeof(req) || memcmp(req, "FGQ1", 4) != 0 ||
            req[5] || req[6] || req[7] || read_le(req + 20, 4))
            return 3;
        uint32_t sequence = (uint32_t)read_le(req + 8, 4);
        uint64_t generation = read_le(req + 12, 8);
        if (!sequence || sequence <= previous) return 3;
        previous = sequence;
        uint64_t now = GetTickCount64();
        if (!tr_tick(&policy, now)) return 3;
        unsigned char result = OK;
        bool quit = false;
        switch (req[4])
        {
            case STATUS:
            case QUIT:
                if (generation) result = BAD_REQUEST;
                else quit = req[4] == QUIT;
                break;
            case STAGE:
                /* Fixed registry configuration, exercised without capture. */
                if (!fog_targeted_profile(1)) { result = REJECTED; break; }
                if (!tr_stage(&policy, generation, 1, now, 10000, 8)) result = REJECTED;
                break;
            case COMMIT:
                if (!tr_commit(&policy, generation, now)) result = REJECTED;
                break;
            case ROLLBACK:
                if (!tr_rollback(&policy, generation, now)) result = REJECTED;
                break;
            case REVOKE:
                if (!tr_revoke(&policy, generation)) result = REJECTED;
                break;
            default:
                result = BAD_REQUEST;
                break;
        }
        memset(rep, 0, sizeof(rep));
        memcpy(rep, "FGR1", 4);
        rep[4] = result;
        rep[5] = policy.trial ? 1 : policy.committed ? 2 : 0;
        /* rep[6] is capabilities: zero means live packet admission unavailable. */
        write_le(rep + 8, sequence, 4);
        write_le(rep + 12, policy.generation, 8);
        write_le(rep + 20, GetCurrentProcessId(), 4);
        if (fwrite(rep, 1, sizeof(rep), stdout) != sizeof(rep) || fflush(stdout) == EOF) return 4;
        if (quit) return 0;
    }
    return 3;
}
/* Private inherited pipes. Only the worker performs blocking I/O; the packet
 * owner consumes a single bounded slot and never waits for the Agent. */
static HANDLE control_input, control_output, control_event, control_worker;
static volatile LONG slot, disconnected;
static DWORD disconnect_reason, disconnect_error;
static unsigned char live_request[FRAME_SIZE], live_reply[FRAME_SIZE];
static uint32_t live_sequence;
static uint64_t last_contact;
static unsigned char capabilities = 1;

static DWORD WINAPI control_io(LPVOID unused)
{
    unsigned char buffer[FRAME_SIZE];
    (void)unused;
    for (;;)
    {
        DWORD count, received = 0;
        while (received < FRAME_SIZE)
        {
            if (!ReadFile(control_input, buffer + received, FRAME_SIZE - received, &count, NULL))
            {
                DWORD error = GetLastError(), available;
                /* Some retained Cygwin runtimes mark inherited pipe handles
                 * nonblocking. An empty connected pipe is not owner EOF. */
                if (error == ERROR_NO_DATA && PeekNamedPipe(control_input, NULL, 0, NULL, &available, NULL))
                { Sleep(25); continue; }
                disconnect_reason = 1; disconnect_error = error; goto closed;
            }
            if (!count) { disconnect_reason = 1; disconnect_error = 0; goto closed; }
            received += count;
        }
        memcpy(live_request, buffer, FRAME_SIZE);
        InterlockedExchange(&slot, 1);
        if (WaitForSingleObject(control_event, 2000) != WAIT_OBJECT_0 ||
            InterlockedCompareExchange(&slot, 2, 2) != 2)
        { disconnect_reason = 2; disconnect_error = GetLastError(); goto closed; }
        if (!WriteFile(control_output, live_reply, FRAME_SIZE, &count, NULL) || count != FRAME_SIZE)
        { disconnect_reason = 3; disconnect_error = GetLastError(); goto closed; }
        InterlockedExchange(&slot, 0);
    }
closed:
    InterlockedExchange(&disconnected, 1);
    return 0;
}

bool fog_targeted_control_prepare(void)
{
    HANDLE process = GetCurrentProcess();
    if (GetFileType(GetStdHandle(STD_INPUT_HANDLE)) != FILE_TYPE_PIPE ||
        GetFileType(GetStdHandle(STD_OUTPUT_HANDLE)) != FILE_TYPE_PIPE ||
        !DuplicateHandle(process, GetStdHandle(STD_INPUT_HANDLE), process,
            &control_input, 0, FALSE, DUPLICATE_SAME_ACCESS) ||
        !DuplicateHandle(process, GetStdHandle(STD_OUTPUT_HANDLE), process,
            &control_output, 0, FALSE, DUPLICATE_SAME_ACCESS))
        return false;
    /* Ordinary Engine logging cannot enter the binary control stream. */
    if (dup2(fileno(stderr), fileno(stdout)) < 0) return false;
    return fog_targeted_init();
}

bool fog_targeted_control_start(void)
{
    if (!fog_targeted_enabled()) return true;
    if (control_worker) return true;
    last_contact = GetTickCount64();
    control_event = CreateEvent(NULL, FALSE, FALSE, NULL);
    if (!control_event) return false;
    control_worker = CreateThread(NULL, 0, control_io, NULL, 0, NULL);
    return control_worker != NULL;
}

void fog_targeted_control_poll(void)
{
    if (!control_worker) return;
    tr_policy *p = fog_targeted_policy();
    uint64_t now = GetTickCount64();
    tr_tick(p, now);
    if (InterlockedCompareExchange(&disconnected, 0, 0))
    {
        if (p->trial || p->committed) tr_invalidate_network(p);
        return;
    }
    if (now - last_contact >= 15000 && (p->trial || p->committed))
        tr_invalidate_network(p);
    if (InterlockedCompareExchange(&slot, 1, 1) != 1) return;
    unsigned char result = OK;
    uint32_t sequence = (uint32_t)read_le(live_request + 8, 4);
    uint64_t generation = read_le(live_request + 12, 8);
    unsigned char op = live_request[4], id = live_request[5];
    if (memcmp(live_request, "FGQ1", 4) || live_request[6] || live_request[7] ||
        read_le(live_request + 20, 4) || !sequence || sequence <= live_sequence ||
        (op != STAGE && id))
        result = BAD_REQUEST;
    else
    {
        live_sequence = sequence;
        last_contact = now;
        switch (op)
        {
            case STATUS: if (generation) result = BAD_REQUEST; break;
            case STAGE:
                if (!fog_targeted_profile(id) || !tr_stage(p, generation, id, now, 30000, 8)) result = REJECTED;
                break;
            case COMMIT: if (!tr_commit(p, generation, now)) result = REJECTED; break;
            case ROLLBACK: if (!tr_rollback(p, generation, now)) result = REJECTED; break;
            case REVOKE: if (!tr_revoke(p, generation)) result = REJECTED; break;
            /* Network invalidation clears future selection, preserving bound flows.
             * It is generation guarded, like every mutating command. */
            default: result = BAD_REQUEST; break;
        }
    }
    memset(live_reply, 0, FRAME_SIZE);
    memcpy(live_reply, "FGR1", 4);
    live_reply[4] = result;
    live_reply[5] = p->trial ? 1 : p->committed ? 2 : 0;
    live_reply[6] = capabilities;
    write_le(live_reply + 8, sequence, 4);
    write_le(live_reply + 12, p->generation, 8);
    write_le(live_reply + 20, GetCurrentProcessId(), 4);
    InterlockedExchange(&slot, 2);
    SetEvent(control_event);
}

void fog_targeted_control_close(void)
{
    if (control_worker)
    {
        InterlockedExchange(&disconnected, 1);
        CancelSynchronousIo(control_worker);
        SetEvent(control_event);
        /* Process exit owns final worker cleanup; never block packet shutdown. */
    }
}

int fog_targeted_control_host_check(void)
{
    /* Same asynchronous private channel and retained registry, but no driver.
     * Capability 2 is deliberately rejected by a normal Agent transport. */
    if (!fog_targeted_control_prepare()) return 2;
    capabilities = 2;
    if (!fog_targeted_control_start()) return 2;
    while (!InterlockedCompareExchange(&disconnected, 0, 0))
    {
        fog_targeted_control_poll();
        Sleep(10);
    }
    fog_targeted_control_close();
    if (disconnect_reason != 1 || (disconnect_error && disconnect_error != ERROR_BROKEN_PIPE))
        fprintf(stderr, "Private control closed: reason=%lu win32=%lu slot=%ld\n",
            (unsigned long)disconnect_reason, (unsigned long)disconnect_error, (long)slot);
    return 0;
}
#endif
