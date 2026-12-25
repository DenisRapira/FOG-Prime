#include "policy.h"
#include <string.h>

void tr_init(tr_policy *p)
{
    memset(p, 0, sizeof(*p));
    p->generation = 1;
}

bool tr_tick(tr_policy *p, uint64_t now)
{
    if (now < p->last_now) return false;
    p->last_now = now;
    if (p->trial && now >= p->deadline) {
        p->trial = false;
        p->candidate = 0;
        p->remaining = 0;
        /* Stage reserves one generation for this transition. */
        ++p->generation;
    }
    return true;
}

bool tr_stage(tr_policy *p, uint64_t expected, uint32_t id,
              uint64_t now, uint64_t ttl, uint32_t count)
{
    if (!tr_tick(p, now) || expected != p->generation || p->trial || !id ||
        !ttl || ttl > TR_MAX_TTL_MS || !count || count > TR_MAX_ADMISSIONS ||
        now > UINT64_MAX - ttl || p->generation >= UINT64_MAX - 1)
        return false;
    ++p->generation;
    p->candidate = id;
    p->deadline = now + ttl;
    p->remaining = count;
    p->trial = true;
    return true;
}

bool tr_commit(tr_policy *p, uint64_t gen, uint64_t now)
{
    if (!tr_tick(p, now) || !p->trial || gen != p->generation) return false;
    p->committed = p->candidate;
    p->candidate = 0;
    p->remaining = 0;
    p->trial = false;
    /* Same selection generation: pending SYN snapshots remain eligible. */
    return true;
}

bool tr_rollback(tr_policy *p, uint64_t gen, uint64_t now)
{
    if (!tr_tick(p, now) || !p->trial || gen != p->generation) return false;
    p->candidate = 0;
    p->remaining = 0;
    p->trial = false;
    ++p->generation;
    return true;
}

void tr_invalidate_network(tr_policy *p)
{
    p->committed = 0;
    p->candidate = 0;
    p->remaining = 0;
    p->deadline = 0;
    p->trial = false;
    /* Never wrap and reuse a generation. Exhaustion permanently blocks stage. */
    if (p->generation != UINT64_MAX) ++p->generation;
}

bool tr_revoke(tr_policy *p, uint64_t gen)
{
    if (gen != p->generation) return false;
    tr_invalidate_network(p);
    return true;
}

void tr_observe(tr_policy *p, tr_flow *f, uint8_t proto, bool outbound,
                uint8_t flags, size_t payload, const void *dp,
                uint32_t original_id, uint64_t now)
{
    if (f->initialized) return;
    f->initialized = true;
    f->original_dp = dp;
    f->decision = original_id;
    if (!tr_tick(p, now) || proto != 6 || !outbound || flags != 0x02 || payload)
        return;
    f->generation = p->generation;
    f->offered_profile = p->trial ? p->candidate : p->committed;
    f->pending = f->offered_profile != 0;
}

uint32_t tr_classify(tr_policy *p, tr_flow *f, tr_evidence evidence,
                     const unsigned char *sni, size_t len, uint64_t now)
{
    static const char target[] = "gateway.discord.gg";
    if (!f->initialized || !f->pending) return f->decision;
    if (!tr_tick(p, now) || f->generation != p->generation ||
        (!p->trial && !p->committed)) {
        f->pending = false;
        return f->decision;
    }
    if (evidence == TR_INCOMPLETE) return f->decision;
    f->pending = false;
    if (evidence != TR_VALID_TLS_SNI || !sni || len != sizeof(target) - 1 ||
        memcmp(sni, target, sizeof(target) - 1) != 0)
        return f->decision;
    if (p->trial) {
        if (!p->remaining) return f->decision;
        --p->remaining;
    }
    f->decision = f->offered_profile;
    f->selected = true;
    return f->decision;
}
