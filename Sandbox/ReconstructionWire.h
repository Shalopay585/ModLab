#pragma once
// A single session has one active reconstruction surface. No pointers, variable-length
// input, resource handles, GPU commands, strings or executable data in the request.
namespace reconstruction {
struct Request {
    float mode,width,height,reset;
    float jitterX,jitterY,ms,pad;
    float view[16],projection[16];
};
static_assert(sizeof(Request)==160);
struct Command {
    Request frame;
    LUID adapter;
    UINT targetW,targetH;
    UINT action,id;
};
enum : UINT { Open=1, Frame, Release };
struct Reply {
    HANDLE textures[8]; // helper -> restricted renderer only
    UINT id;
    int status;
};
struct Channel { Command command; Reply reply; };
struct Link { HANDLE mapping,send,receive; };
static_assert(sizeof(Command)==184 && sizeof(Channel)==256 && sizeof(Link)==24);
}
