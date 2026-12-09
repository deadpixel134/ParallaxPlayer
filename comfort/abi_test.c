#include "comfort.h"
#include <stddef.h>
int main(void) {
    pc_context *c = pc_create();
    pc_output o;
    if (!c || pc_reset(c) != 2)
        return 1;
    pc_update(c, 2, NULL, 0, NULL, 0, 160, 120, 0, 0, 0);
    pc_sample(c, 1, 0, &o);
    if (o.status != PC_OVER_BUDGET || o.left_u || o.right_u)
        return 2;
    pc_sample(c, 0, 0, &o);
    pc_destroy(c);
    return o.status != PC_OFF || o.left_u || o.right_u;
}
