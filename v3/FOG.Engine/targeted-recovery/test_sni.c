#include "targeted_sni.h"
#include "flow_evidence.h"
#include <assert.h>
#include <stdbool.h>
#include <stdio.h>
#include <string.h>

static void u16(uint8_t *p, size_t n) { p[0] = (uint8_t)(n >> 8); p[1] = (uint8_t)n; }

static size_t hello(uint8_t *p, const char *name, bool duplicate, bool ech)
{
    size_t n = strlen(name), end = 52;
    memset(p, 0, 256);
    p[0] = 22; p[1] = 3; p[2] = 1; p[5] = 1; p[9] = 3; p[10] = 3;
    p[45] = 2; p[46] = 0x13; p[47] = 1; p[48] = 1;
    for (unsigned i = 0; i < (duplicate ? 2u : 1u); ++i) {
        u16(p + end + 2, n + 5);
        u16(p + end + 4, n + 3);
        u16(p + end + 7, n);
        memcpy(p + end + 9, name, n);
        end += n + 9;
    }
    if (ech) { u16(p + end, 0xfe0d); end += 4; }
    u16(p + 50, end - 52);
    u16(p + 7, end - 9);
    u16(p + 3, end - 5);
    return end;
}

int main(void)
{
    uint8_t p[256];
    const char *host = "gateway.discord.gg";
    size_t n = hello(p, host, false, false);
    assert(fog_classify_discord_hello(p, n) == FOG_HELLO_DISCORD);
    assert(fog_classify_discord_hello(p, n + 1) == FOG_HELLO_INVALID);
    for (size_t i = 0; i < n; ++i)
        assert(fog_classify_discord_hello(p, i) == FOG_HELLO_INCOMPLETE);
    p[63] = 0;
    assert(fog_classify_discord_hello(p, n) == FOG_HELLO_INVALID);
    n = hello(p, host, true, false);
    assert(fog_classify_discord_hello(p, n) == FOG_HELLO_INVALID);
    n = hello(p, host, false, true);
    assert(fog_classify_discord_hello(p, n) == FOG_HELLO_OTHER);
    n = hello(p, "gateway.discord.gg.example", false, false);
    assert(fog_classify_discord_hello(p, n) == FOG_HELLO_OTHER);
    n = hello(p, host, false, false);
    p[8]--;
    assert(fog_classify_discord_hello(p, n) == FOG_HELLO_INVALID);
    {
        tr_policy policy;
        tr_flow existing = {0}, ambiguous = {0}, eligible = {0}, after_rollback = {0}, udp = {0};
        tr_init(&policy);
        tr_observe(&policy, &existing, 6, true, 2, 0, NULL, 1, 0);
        assert(tr_stage(&policy, policy.generation, 2, 1, 100, 4));
        tr_observe(&policy, &ambiguous, 6, true, 2, 0, NULL, 1, 2);
        tr_observe(&policy, &eligible, 6, true, 2, 0, NULL, 1, 2);
        tr_observe(&policy, &udp, 17, true, 2, 0, NULL, 1, 2);
        n = hello(p, host, false, false);
        assert(tr_apply_original_client_hello(&policy, &existing, p, n, true, 3) == 1);
        assert(tr_apply_original_client_hello(&policy, &ambiguous, p, n, false, 3) == 1);
        assert(tr_apply_original_client_hello(&policy, &ambiguous, p, n, true, 3) == 1);
        assert(tr_apply_original_client_hello(&policy, &udp, p, n, true, 3) == 1);
        assert(tr_apply_original_client_hello(&policy, &eligible, p, n - 1, true, 3) == 1);
        assert(!eligible.selected && eligible.pending);
        assert(tr_apply_original_client_hello(&policy, &eligible, p, n, true, 4) == 2);
        assert(policy.remaining == 3);
        assert(tr_rollback(&policy, policy.generation, 5));
        assert(tr_apply_original_client_hello(&policy, &eligible, p, n, true, 6) == 2);
        tr_observe(&policy, &after_rollback, 6, true, 2, 0, NULL, 1, 6);
        assert(tr_apply_original_client_hello(&policy, &after_rollback, p, n, true, 7) == 1);
    }
    puts("PASS: strict TLS evidence; full target, every truncated prefix, duplicate/embedded NUL/ECH and lookalike");
    return 0;
}
