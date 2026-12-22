// GPU-only test. Do not stage player or mod content.
#define MODLAB_STANDARD_CONTAINER
#define MODLAB_PRISM
#include "../Sandbox/Isolation.h"
int wmain(int argc,wchar_t** args) {
    if(argc!=2)return 1;
    Profile profile;
    auto base=fs::current_path();
    auto root=base/profile.name;
    auto sid=sidString(profile.sid);
    directory(root,L"(A;OICI;GRGX;;;"+sid+L")");
    fs::copy_file(base/L"ReconstructionCheck.exe",root/L"ReconstructionCheck.exe");
    fs::copy_file(args[1],root/L"View.hlsl");
    directory(profile.scratch(),L"(A;OICI;0x1301bf;;;"+sid+L")S:(ML;OICI;NW;;;LW)");
    DWORD code=1;
    {
        Child child(profile,root/L"ReconstructionCheck.exe",L"View.hlsl",false,base);
        code=child.finish(60000);
    }
    if(!code) {
        float ranges[3][2][2]{};
        std::ifstream stats(profile.scratch()/L"edges.bin",std::ios::binary);
        require(bool(stats.read(reinterpret_cast<char*>(ranges),sizeof ranges)),"Missing edge measurements");
        for(int t=0;t<3;t++) {
            auto& a=ranges[t];
            std::cout<<(t==0?"Native RR":t==1?"Quality SR":"Quality RR")<<" edge span in output pixels, XY: same sign "
                <<a[0][0]<<" "<<a[0][1]<<", opposite sign "<<a[1][0]<<" "<<a[1][1]<<std::endl;
            // Denoisers can damp the negative control too. Require subpixel stability
            // and improvement over the wrong sign, not a particular size of failure.
            for(int k=0;k<2;k++)if(!(a[1][k]>=0 && a[1][k]<.15f && a[1][k]*2<a[0][k]))code=16;
        }
    }
    require(root.parent_path()==base && root.filename().wstring().find(L"ModLab.S1.")==0,"Staged path");
    fs::remove_all(root);profile.cleanup();
    if(code)std::cerr<<"Reconstruction fixture failed "<<int(code)<<std::endl;
    else std::cout<<"PASS  AppContainer invalid request, jitter convention, reset, readback, state restoration and disable"<<std::endl;
    return int(code);
}
