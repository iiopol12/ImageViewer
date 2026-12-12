#include <windows.h>
#include <stdio.h>
#include <stdlib.h>
typedef struct ID3DBlobVtbl { void* qi; ULONG (__stdcall *AddRef)(void*); ULONG (__stdcall *Release)(void*); void* (__stdcall *GetBufferPointer)(void*); SIZE_T (__stdcall *GetBufferSize)(void*); } ID3DBlobVtbl;
typedef struct ID3DBlob { ID3DBlobVtbl* v; } ID3DBlob;
typedef HRESULT (WINAPI *PD3DCompile)(LPCVOID, SIZE_T, LPCSTR, const void*, void*, LPCSTR, LPCSTR, UINT, UINT, ID3DBlob**, ID3DBlob**);
typedef HRESULT (WINAPI *PD3DDisassemble)(LPCVOID, SIZE_T, UINT, LPCSTR, ID3DBlob**);
int main(int argc, char** argv) {
  if (argc < 5) { printf("usage: in.hlsl entry profile out.ps\n"); return 2; }
  HMODULE m = LoadLibraryA("D3DCompiler_43.dll"); if (!m) { printf("load fail\n"); return 3; }
  PD3DCompile c = (PD3DCompile)GetProcAddress(m, "D3DCompile");
  PD3DDisassemble d = (PD3DDisassemble)GetProcAddress(m, "D3DDisassemble");
  FILE* f = fopen(argv[1], "rb"); fseek(f,0,SEEK_END); long n=ftell(f); fseek(f,0,SEEK_SET); char* src=malloc(n); fread(src,1,n,f); fclose(f);
  ID3DBlob *code=NULL,*err=NULL;
  HRESULT hr = c(src, n, argv[1], NULL, NULL, argv[2], argv[3], (1<<15), 0, &code, &err);
  if (err) { printf("%s\n", (char*)err->v->GetBufferPointer(err)); }
  if (FAILED(hr)) { printf("FAILED hr=0x%08lx\n", hr); return 1; }
  FILE* o=fopen(argv[4],"wb"); fwrite(code->v->GetBufferPointer(code),1,code->v->GetBufferSize(code),o); fclose(o);
  printf("OK %zu bytes\n", (size_t)code->v->GetBufferSize(code));
  if (d) { ID3DBlob* dis=NULL; if (SUCCEEDED(d(code->v->GetBufferPointer(code), code->v->GetBufferSize(code), 0, NULL, &dis))) printf("%s\n",(char*)dis->v->GetBufferPointer(dis)); }
  return 0;
}
