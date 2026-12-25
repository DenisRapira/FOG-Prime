#include "policy.h"
#include <assert.h>
#include <stdio.h>

static tr_flow start(tr_policy *p, uint64_t now)
{
    tr_flow f = {0};
    tr_observe(p, &f, 6, true, 2, 0, NULL, 42, now);
    return f;
}

static uint32_t classify(tr_policy *p, tr_flow *f, uint64_t now)
{
    static const unsigned char host[] = "gateway.discord.gg";
    return tr_classify(p, f, TR_VALID_TLS_SNI, host, sizeof(host) - 1, now);
}

int main(void)
{
    tr_policy p;
    tr_init(&p);
    tr_flow existing = start(&p, 0);
    assert(!tr_stage(&p, 1, 0, 0, 10, 1));
    assert(!tr_stage(&p, 1, 1, 0, TR_MAX_TTL_MS + 1, 1));
    assert(!tr_stage(&p, 1, 1, 0, 10, TR_MAX_ADMISSIONS + 1));
    assert(tr_stage(&p, 1, 1, 0, 10, 1));
    assert(!tr_commit(&p, 1, 1) && !tr_rollback(&p, 1, 1));
    assert(!tr_tick(&p, 0));
    assert(classify(&p, &existing, 1) == 42);
    tr_flow first = start(&p, 1), overflow = start(&p, 1);
    assert(classify(&p, &first, 1) == 1 && p.remaining == 0);
    assert(classify(&p, &overflow, 1) == 42);
    assert(tr_commit(&p, 2, 1));
    assert(tr_stage(&p, 2, 2, 2, 10, 1));
    tr_flow pending = start(&p, 2);
    assert(!tr_commit(&p, 3, 12) && !p.trial);
    assert(classify(&p, &pending, 12) == 42);
    tr_flow restored = start(&p, 12);
    assert(classify(&p, &restored, 12) == 1);
    assert(tr_stage(&p, 4, 2, 12, 10, 1));
    assert(tr_rollback(&p, 5, 13));
    tr_flow after = start(&p, 13);
    assert(classify(&p, &after, 13) == 1);
    assert(!tr_revoke(&p, 5));
    tr_invalidate_network(&p);
    assert(!p.trial && !p.committed);
    assert(classify(&p, &first, 14) == 1);
    tr_flow other_network = start(&p, 14);
    assert(classify(&p, &other_network, 14) == 42);

    tr_init(&p);
    assert(!tr_stage(&p, 1, 1, UINT64_MAX - 1, 2, 1));
    p.generation = UINT64_MAX - 1;
    assert(!tr_stage(&p, p.generation, 1, UINT64_MAX - 1, 1, 1));
    tr_invalidate_network(&p);
    tr_invalidate_network(&p);
    assert(p.generation == UINT64_MAX);
    puts("PASS: policy limits, stale commands, expiry, rollback, network change and overflow");
    return 0;
}
