/* Prints the certificate, or - with the fingerprint - state and cycle times of a CPU (read only).
 *   info <host>                 certificate of the CPU
 *   info <host> <sha256>        state and cycle times
 */
#include <stdio.h>
#include "s7plus_open.h"

static int show(const char *label, char *json)
{
    printf("%s: %s\n", label, json);
    int failed = json[6] == 'f';           /* {"ok":false,... */
    s7p_free(json);
    return failed;
}

int main(int argc, char **argv)
{
    if (argc < 2) {
        fprintf(stderr, "usage: info <host> [cert-sha256]\n");
        return 2;
    }
    show("version", s7p_version());
    if (argc == 2) return show("certificate", s7p_certificate(argv[1], 102, 5000));

    s7p_handle h = s7p_open(argv[1], 102, 5000);
    int rc = show("connect", s7p_connect(h, argv[2], NULL, NULL));
    if (!rc) {
        rc |= show("cpu_state", s7p_cpu_state(h));
        rc |= show("cycle_times", s7p_cycle_times(h));
    }
    s7p_close(h);
    return rc;
}
