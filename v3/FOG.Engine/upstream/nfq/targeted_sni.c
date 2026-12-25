#include "targeted_sni.h"

#include <stdbool.h>
#include <string.h>

static size_t read16(const uint8_t *p)
{
    return ((size_t)p[0] << 8) | p[1];
}

static bool consume(const uint8_t **p, size_t *left, size_t n)
{
    if (n > *left) return false;
    *p += n;
    *left -= n;
    return true;
}

fog_hello_result fog_classify_discord_hello(const uint8_t *record, size_t length)
{
    static const char host[] = "gateway.discord.gg";
    if (!record) return FOG_HELLO_INVALID;
    if (length < 5) return FOG_HELLO_INCOMPLETE;
    if (record[0] != 22) return FOG_HELLO_OTHER;
    if (record[1] != 3 || record[2] < 1 || record[2] > 3) return FOG_HELLO_INVALID;
    size_t left = read16(record + 3);
    if (left < 4 || left > 16384) return FOG_HELLO_INVALID;
    if (length - 5 < left) return FOG_HELLO_INCOMPLETE;
    if (length - 5 != left) return FOG_HELLO_INVALID;
    const uint8_t *p = record + 5;
    if (p[0] != 1) return FOG_HELLO_OTHER;
    size_t body = ((size_t)p[1] << 16) | ((size_t)p[2] << 8) | p[3];
    /* Do not classify a ClientHello fragmented across multiple TLS records. */
    if (body != left - 4) return FOG_HELLO_INVALID;
    if (!consume(&p, &left, 4) || left < 2 || p[0] != 3 || p[1] < 1 || p[1] > 3 ||
        !consume(&p, &left, 34) || left < 1) return FOG_HELLO_INVALID;
    size_t n = *p;
    if (n > 32 || !consume(&p, &left, n + 1) || left < 2) return FOG_HELLO_INVALID;
    n = read16(p);
    if (n < 2 || (n & 1) || !consume(&p, &left, n + 2) || left < 1)
        return FOG_HELLO_INVALID;
    n = *p;
    if (n == 0 || !consume(&p, &left, n + 1)) return FOG_HELLO_INVALID;
    if (left == 0) return FOG_HELLO_OTHER;
    if (left < 2 || read16(p) != left - 2 || !consume(&p, &left, 2)) return FOG_HELLO_INVALID;

    bool seen_name = false, matches = false, encrypted = false;
    while (left)
    {
        if (left < 4) return FOG_HELLO_INVALID;
        size_t kind = read16(p), ext = read16(p + 2);
        if (!consume(&p, &left, 4) || ext > left) return FOG_HELLO_INVALID;
        if (kind == 0)
        {
            if (seen_name || ext < 6 || read16(p) != ext - 2 || p[2] != 0 ||
                read16(p + 3) != ext - 5 || memchr(p + 5, '\0', ext - 5))
                return FOG_HELLO_INVALID;
            seen_name = true;
            matches = ext - 5 == sizeof(host) - 1 && memcmp(p + 5, host, sizeof(host) - 1) == 0;
        }
        /* An ECH outer name is not proof of the encrypted destination. */
        if (kind == 0xfe0d) encrypted = true;
        if (!consume(&p, &left, ext)) return FOG_HELLO_INVALID;
    }
    return matches && !encrypted ? FOG_HELLO_DISCORD : FOG_HELLO_OTHER;
}
