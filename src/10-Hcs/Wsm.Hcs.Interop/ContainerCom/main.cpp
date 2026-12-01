#include <windows.h>
#include <cstdio>
#include <cstdlib>
#include "ContainerCom.h"

void* __RPC_USER MIDL_user_allocate(size_t size)
{
    return std::malloc(size);
}

void __RPC_USER MIDL_user_free(void* pointer)
{
    std::free(pointer);
}

int main()
{
    RPC_BINDING_HANDLE bindingHandle = nullptr;
    RPC_WSTR binding = nullptr;
    auto status = RpcStringBindingComposeW(
        nullptr,
        reinterpret_cast<RPC_WSTR>(const_cast<wchar_t*>(L"ncacn_hvsocket")),
        reinterpret_cast<RPC_WSTR>(const_cast<wchar_t*>(L"parent")),
        reinterpret_cast<RPC_WSTR>(const_cast<wchar_t*>(L"F58797F6-C9F3-4D63-9BD4-E52AC020E586")),
        nullptr,
        &binding);
    if (status == RPC_S_OK)
    {
        status = RpcBindingFromStringBindingW(binding, &bindingHandle);
    }

    if (status == RPC_S_OK)
    {
        long result = -1;
        RpcTryExcept
        {
            result = ContainerCom_SessionLoggedOff(bindingHandle);
            std::printf("ContainerCom_SessionLoggedOff=%ld\n", result);
        }
        RpcExcept(1)
        {
            result = static_cast<long>(RpcExceptionCode());
            std::printf("ContainerCom_SessionLoggedOff exception=%ld\n", result);
        }
        RpcEndExcept
        RpcBindingFree(&bindingHandle);
        RpcStringFreeW(&binding);
        return result == 0 ? 0 : 2;
    }

    std::printf("RPC binding failed=%ld\n", status);
    return 3;
}
