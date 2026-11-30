/* imul, then an x87 compare read through fnstsw/sahf: is ZF what the compare said? */
#include <stdio.h>
static double x = 2.0, y = 2.0;
static int g = 3;
int after_imul(void)
{
    unsigned char z, p; int k;
    __asm__ volatile(
        "movl %[g], %%eax\n"
        "imull $7, %%eax, %%eax\n"
        "movl %%eax, %[k]\n"
        "fldl %[x]\n"
        "fcompl %[y]\n"
        "fnstsw %%ax\n"
        "sahf\n"
        "setz %[z]\n"
        "setp %[p]\n"
        : [z] "=m" (z), [p] "=m" (p), [k] "=m" (k)
        : [g] "m" (g), [x] "m" (x), [y] "m" (y)
        : "eax", "cc");
    return z | (p << 1);
}
int after_add(void)
{
    unsigned char z, p; int k;
    __asm__ volatile(
        "movl %[g], %%eax\n"
        "addl $7, %%eax\n"
        "movl %%eax, %[k]\n"
        "fldl %[x]\n"
        "fcompl %[y]\n"
        "fnstsw %%ax\n"
        "sahf\n"
        "setz %[z]\n"
        "setp %[p]\n"
        : [z] "=m" (z), [p] "=m" (p), [k] "=m" (k)
        : [g] "m" (g), [x] "m" (x), [y] "m" (y)
        : "eax", "cc");
    return z | (p << 1);
}
int main(void)
{
    printf("2.0 compared with 2.0, ZF and PF after sahf (1 is right: equal, ordered)\n");
    printf("after add:  %d\n", after_add());
    printf("after imul: %d\n", after_imul());
    return 0;
}
