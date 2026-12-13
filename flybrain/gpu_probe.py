"""Optional offline OpenCL fp64 test for the first GPU. Never used on the flight path."""

import ctypes as ct
import time

import numpy as np

kernel_source = r"""
#pragma OPENCL EXTENSION cl_khr_fp64 : enable
#pragma OPENCL FP_CONTRACT OFF
typedef struct {double v,g; int until,id;} Cell;
#define REST (-0.052000000000000005)
inline int activate(__global Cell *c, __global int *map,__global int *info,int id){
    int a=map[id];
    if(a<0){
        a=atomic_inc(info);
        map[id]=a;
        c[a]=(Cell){REST,0.,0,id};
    }
    return a;
}
__kernel void update(__global Cell *c,__global int *map,__global int *info,__global const int *lock,__global int *out){
    int t=info[1],count=info[0];
    for(int a=get_global_id(0);a<count;a+=get_global_size(0)){
        Cell x=c[a]; if(x.until>t)continue;
        x.v=-0.00025935108198051754 + (0.004937935295309026*x.g+0.9950124791926823*x.v);
        x.g*=0.9801986733067553;
        if(x.v > -0.045){
            int num=atomic_inc(out+t*256);
            if(num<255)out[t*256+1+num]=x.id;
            x.v=REST;x.g=0.;x.until=t+lock[x.id];
        }
        c[a]=x;
    }
}
__kernel void send(__global Cell *c,__global int *map,__global int *info,__global const int *lock,__global int *out,
         __global const int* row,__global const int* to,__global const double* w,__global const int* stim){
    int t=info[1],tid=get_local_id(0),group=get_local_size(0);
    __local int ids[256];
    __global int *f=out+t*256;
    if(tid==0){
        int num=min(f[0],255);
        for(int j=1;j<=num;j++){
            int id=f[j],k=j;
            while(k>1 && f[k-1]>id){ f[k]=f[k-1];k--; }
            f[k]=id;
        }
    }
    if(t>=18){
        __global int *s=out+(t-18)*256;
        for(int k=tid;k<256;k+=group)ids[k]=s[k];
        barrier(CLK_LOCAL_MEM_FENCE|CLK_GLOBAL_MEM_FENCE);
        int size=min(ids[0],255);
        for(int q=1;q<=size;q++){
            int i=ids[q];
            for(int j=row[i]+tid;j<row[i+1];j+=group){
                int a=activate(c,map,info,to[j]);
                if(c[a].until<=t)c[a].g+=w[j];
            }
            barrier(CLK_GLOBAL_MEM_FENCE);
        }
    }
    if(tid<21){
        int id=stim[t*22+tid];
        if(id>=0){
            int a=activate(c,map,info,id);
            if(c[a].until<=t)c[a].v+=0.06875;
        }
    }
    barrier(CLK_GLOBAL_MEM_FENCE);
    if(tid==0)info[1]=t+1;
}
"""


def measure(graph, cases):
    """One short-lived offline process. The ordered fanout assumes unique targets per row."""
    offset, dst, w, n, ind = graph.row, graph.dst, graph.w, graph.n, graph.inputs
    # Check the assumption before using non-atomic additions within a row.
    for a, b in zip(offset[:-1], offset[1:]):
        if b - a > 1 and len(np.unique(dst[a:b])) != b - a:
            raise ValueError("duplicate target")
    result = {}
    lib = ct.WinDLL("OpenCL.dll")
    P = ct.c_void_p
    Int = ct.c_int
    Z = ct.c_size_t
    L = ct.c_uint64
    addr = ct.byref

    def cl(fn, ret, *args):
        f = getattr(lib, "cl" + fn)
        f.argtypes = args
        f.restype = ret
        return f

    def ok(code):
        if code:
            raise RuntimeError(code)

    def created(f, *args):
        e = Int()
        val = f(*args, addr(e))
        ok(e.value)
        return P(val)

    platform = P()
    device = P()
    ok(cl("GetPlatformIDs", Int, Int, P, P)(1, addr(platform), None))
    ok(cl("GetDeviceIDs", Int, P, L, Int, P, P)(platform, 4, 1, addr(device), None))
    name = ct.create_string_buffer(512)
    ok(cl("GetDeviceInfo", Int, P, Int, Z, P, P)(device, 0x102B, 512, name, None))
    print("Using OpenCL GPU", name.value)
    ctx = created(cl("CreateContext", P, P, Int, P, P, P, P), None, 1, addr(device), None, None)
    queue = created(cl("CreateCommandQueue", P, P, P, L, P), ctx, device, 0)
    src = ct.c_char_p(kernel_source.encode())
    program = created(cl("CreateProgramWithSource", P, P, Int, P, P, P), ctx, 1, addr(src), None)
    res = cl("BuildProgram", Int, P, Int, P, P, P, P)(program, 1, addr(device), None, None, None)
    if res:
        err = ct.create_string_buffer(5000)
        cl("GetProgramBuildInfo", Int, P, P, Int, Z, P, P)(program, device, 0x1183, len(err), err, None)
        print(err.value)
        ok(res)

    def kern(s):
        return created(cl("CreateKernel", P, P, ct.c_char_p, P), program, s)

    u = kern(b"update")
    syn = kern(b"send")
    create = cl("CreateBuffer", P, P, L, Z, P, P)

    def buf(array):
        assert array.flags.c_contiguous
        return created(create, ctx, 33, array.nbytes, array.ctypes.data)

    read = cl("EnqueueReadBuffer", Int, P, P, Int, Z, Z, P, Int, P, P)
    release = cl("ReleaseMemObject", Int, P)
    arg = cl("SetKernelArg", Int, P, Int, Z, P)
    enq = cl("EnqueueNDRangeKernel", Int, P, P, Int, P, P, P, Int, P, P)
    fix = [buf(x) for x in [offset, dst, w]]
    loc = addr(Z(128))
    gu = addr(Z(16384))
    lock = np.full(n, 22, np.int32)
    lock[ind] = 1
    for tag, drive, expected in cases:
        arr = np.full((len(drive), 22), -1, np.int32)
        arr[:, :21] = np.where(drive, ind, -1)
        meta = np.zeros(2, np.int32)
        out = np.zeros((len(arr), 256), np.int32)
        bs = [
            buf(x) for x in [np.zeros(n * 24, np.uint8), np.full(n, -1, np.int32), meta, lock, out, arr]
        ]
        for func, buffers in [(u, bs[:5]), (syn, bs[:5] + fix + [bs[-1]])]:
            for i, mem in enumerate(buffers):
                ok(arg(func, i, ct.sizeof(P), addr(mem)))
        ms = []
        for t in range(0, len(arr), 500):
            st = time.perf_counter()
            for _ in range(500):
                ok(enq(queue, u, 1, None, gu, loc, 0, None, None))
                ok(enq(queue, syn, 1, None, loc, loc, 0, None, None))
            ok(read(queue, bs[4], 1, t * 1024, 500 * 1024, out.ctypes.data + t * 1024, 0, None, None))
            ms.append(1000 * (time.perf_counter() - st))
            if t == 0 or (t + 500) % 10000 == 0:
                print("GPU", tag, t + 500, round(ms[-1], 3))
        ok(read(queue, bs[2], 1, 0, meta.nbytes, meta.ctypes.data, 0, None, None))

        for b in bs:
            ok(release(b))
        if meta[1] != len(arr) or out[:, 0].max() > 255:
            raise ValueError("GPU overflow or incomplete run")
        ticks = np.repeat(np.arange(len(arr), dtype=np.int32), out[:, 0])
        ids = out[:, 1:][np.arange(255) < out[:, :1]]
        if not np.array_equal(np.column_stack((ids, ticks)), expected):
            raise ValueError(f"GPU spikes differ at {tag} Hz")
        result[tag] = dict(device=name.value.decode(), exact=True, touched=int(meta[0]), ms=ms)
    for b in fix:
        ok(release(b))
    for kind, item in [
        ("Kernel", u),
        ("Kernel", syn),
        ("Program", program),
        ("CommandQueue", queue),
        ("Context", ctx),
    ]:
        ok(cl("Release" + kind, Int, P)(item))
    return result
