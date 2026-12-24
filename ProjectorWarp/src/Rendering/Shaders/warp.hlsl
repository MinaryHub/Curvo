// 소스 텍스처를 워핑 메시에 매핑하고
// 내용 배치(반복 / 만화경 / 맞춤 / 자르기) · 테스트 패턴 · 색상 보정 · 엣지 블렌딩을 적용하는 메인 셰이더.

cbuffer WarpConstants : register(b0)
{
    // x=밝기, y=대비, z=감마, w=색상 보정 사용 여부(0/1)
    float4 ColorParams;
    // x=채도, y=cos(색상 회전), z=sin(색상 회전), w=예약
    float4 ColorParams2;
    // xyz=R/G/B 이득, w=예약
    float4 ColorGain;
    // 각 변의 블렌드 폭 (좌, 우, 상, 하) — 0~0.5 정규화
    float4 EdgeBlendWidth;
    // x=블렌드 감마, y=엣지 블렌딩 사용 여부(0/1)
    float4 EdgeBlendParams;
    // x=패턴 모드, y=격자 분할, z=체커 분할, w=링 개수
    float4 PatternParams;
    // x,y=텍스처 UV 스케일(콘텐츠/텍스처 크기), z=출력 종횡비, w=타일 종횡비
    float4 SourceParams;
    // x,y=텍스처 반 텍셀(UV), 콘텐츠 바깥 픽셀이 섞이는 것을 막는다. zw=예약
    float4 SourceTexel;
    // 칸 좌표 → 그림 좌표 행렬의 두 행. w=그 방향으로 빈 곳이 생기는지(0/1)
    float4 PictureRowU;
    float4 PictureRowV;
    // 그림 좌표 0~1 이 가리키는 원본 영역 (왼쪽, 위, 너비, 높이)
    float4 CropRect;
    // x,y=반복 횟수, z=한 칸 걸러 뒤집기(0/1), w=만화경 조각 수(0=끔)
    float4 RepeatParams;
};

Texture2D SourceTexture : register(t0);
SamplerState LinearClampSampler : register(s0);

struct VSInput
{
    float3 Position : POSITION;   // 출력 동차 좌표 (x*w, y*w, w), 좌상단 원점 0~1
    float2 TexCoord : TEXCOORD0;
};

struct PSInput
{
    float4 Position : SV_POSITION;
    float2 TexCoord : TEXCOORD0;
};

PSInput VSMain(VSInput input)
{
    PSInput output;
    // NDC = 2x - 1, 1 - 2y 를 w 배 한 값. 원근 나눗셈과 w <= 0 클리핑은 래스터라이저가 한다.
    output.Position = float4(input.Position.x * 2.0 - input.Position.z,
                             input.Position.z - input.Position.y * 2.0, 0.0, input.Position.z);
    output.TexCoord = input.TexCoord;
    return output;
}

// 선폭이 화면에서 일정하게 보이도록 화면 도함수를 이용한 안티에일리어싱 선.
float AntiAliasedLine(float2 coordinate, float lineWidthPixels)
{
    float2 derivative = fwidth(coordinate);
    float2 distanceToLine = abs(frac(coordinate - 0.5) - 0.5) / max(derivative, 1e-6);
    float minimumDistance = min(distanceToLine.x, distanceToLine.y);
    return 1.0 - saturate(minimumDistance / lineWidthPixels);
}

float3 SmpteColorBar(float u)
{
    int index = (int)floor(saturate(u) * 8.0);
    if (index <= 0) return float3(1.0, 1.0, 1.0);
    if (index == 1) return float3(1.0, 1.0, 0.0);
    if (index == 2) return float3(0.0, 1.0, 1.0);
    if (index == 3) return float3(0.0, 1.0, 0.0);
    if (index == 4) return float3(1.0, 0.0, 1.0);
    if (index == 5) return float3(1.0, 0.0, 0.0);
    if (index == 6) return float3(0.0, 0.0, 1.0);
    return float3(0.0, 0.0, 0.0);
}

float3 EvaluateTestPattern(int mode, float2 uv)
{
    if (mode == 1) // 격자
    {
        float gridLine = AntiAliasedLine(uv * PatternParams.y, 1.0);
        return float3(gridLine, gridLine, gridLine);
    }
    if (mode == 2) // 체커보드
    {
        float2 cell = floor(uv * PatternParams.z);
        float checker = fmod(cell.x + cell.y, 2.0);
        return float3(checker, checker, checker);
    }
    if (mode == 3) // 원형 링
    {
        float2 centered = (uv - 0.5) * float2(SourceParams.z, 1.0);
        float radius = length(centered) * PatternParams.w;
        float ring = 1.0 - saturate(abs(frac(radius) - 0.5) / max(fwidth(radius), 1e-6));
        float crossHair = AntiAliasedLine(uv * 2.0, 1.0);
        return saturate(float3(ring, ring, ring) + crossHair * float3(0.0, 1.0, 0.0));
    }
    if (mode == 4) return SmpteColorBar(uv.x);       // 컬러바
    if (mode == 5) return float3(1.0, 1.0, 1.0);     // 화이트 풀필드
    return float3(0.0, 0.0, 0.0);                    // 블랙 풀필드
}

// 투사 영역 좌표를 반복 칸 하나 안의 좌표로 접는다.
float2 FoldRepeats(float2 uv)
{
    float2 count = RepeatParams.xy;
    float2 cell = clamp(floor(uv * count), 0.0, count - 1.0);
    float2 local = uv * count - cell;
    if (RepeatParams.z > 0.5)
    {
        float2 odd = fmod(cell, 2.0);
        local = lerp(local, 1.0 - local, odd);
    }
    return local;
}

// 부채꼴 조각 하나를 거울처럼 접어 한 바퀴 채운다.
float2 FoldKaleidoscope(float2 tile)
{
    float2 aspect = float2(SourceParams.w, 1.0);
    float2 centered = (tile - 0.5) * aspect;
    float radius = length(centered);
    float slice = 6.28318531 / RepeatParams.w;
    float angle = radius > 1e-6 ? atan2(centered.y, centered.x) : 0.0;
    angle = abs(frac(angle / slice + 0.5) - 0.5) * slice;
    float2 folded = radius * float2(cos(angle), sin(angle)) / aspect + 0.5;
    // 화면보다 멀리 뻗은 곳은 가장자리에서 되접어 줄무늬가 생기지 않게 한다.
    return 1.0 - abs(frac(folded * 0.5) * 2.0 - 1.0);
}

float3 SamplePicture(float2 uv, float2 uvWidth)
{
    float2 tile = FoldRepeats(uv);
    if (RepeatParams.w > 0.5) tile = FoldKaleidoscope(tile);

    float2 picture = float2(dot(PictureRowU.xyz, float3(tile, 1.0)), dot(PictureRowV.xyz, float3(tile, 1.0)));

    // 텍스처 경계의 반 텍셀 안쪽으로 묶어 콘텐츠 바깥(캡처 텍스처의 남는 영역)이 섞이지 않게 한다.
    float2 source = CropRect.xy + saturate(picture) * CropRect.zw;
    float2 sampleAt = clamp(source * SourceParams.xy, SourceTexel.xy, max(SourceParams.xy - SourceTexel.xy, SourceTexel.xy));
    float3 color = SourceTexture.SampleLevel(LinearClampSampler, sampleAt, 0).rgb;

    // 여백은 검게. 도함수는 접기 전 좌표에서 구해야 이음매에 회색 선이 생기지 않는다.
    float2 pictureWidth = float2(
        dot(abs(PictureRowU.xy), uvWidth * RepeatParams.xy),
        dot(abs(PictureRowV.xy), uvWidth * RepeatParams.xy));
    float2 inside = saturate(min(picture, 1.0 - picture) / max(pictureWidth, 1e-6) + 0.5);
    inside = lerp(float2(1.0, 1.0), inside, float2(PictureRowU.w, PictureRowV.w));
    return color * inside.x * inside.y;
}

float3 CorrectColor(float3 color)
{
    color = (color - 0.5) * ColorParams.y + 0.5;   // 대비
    color = color * ColorParams.x * ColorGain.rgb; // 밝기 · 채널 이득

    float luma = dot(color, float3(0.2126, 0.7152, 0.0722));
    color = lerp(float3(luma, luma, luma), color, ColorParams2.x); // 채도

    // 회색축(1,1,1) 둘레로 돌리므로 무채색은 그대로 남는다.
    const float3 axis = float3(0.57735027, 0.57735027, 0.57735027);
    color = color * ColorParams2.y + cross(axis, color) * ColorParams2.z
          + axis * dot(axis, color) * (1.0 - ColorParams2.y);

    return pow(saturate(color), 1.0 / max(ColorParams.z, 1e-3)); // 감마
}

float EdgeFactor(float distanceToEdge, float blendWidth)
{
    if (blendWidth <= 0.0) return 1.0;
    return saturate(distanceToEdge / blendWidth);
}

float4 PSMain(PSInput input) : SV_TARGET
{
    float2 uv = input.TexCoord;
    float2 uvWidth = fwidth(uv);

    int patternMode = (int)PatternParams.x;
    float3 color = patternMode != 0 ? EvaluateTestPattern(patternMode, uv) : SamplePicture(uv, uvWidth);

    if (ColorParams.w > 0.5) color = CorrectColor(color);

    if (EdgeBlendParams.y > 0.5)
    {
        float blend = 1.0;
        blend *= EdgeFactor(uv.x, EdgeBlendWidth.x);
        blend *= EdgeFactor(1.0 - uv.x, EdgeBlendWidth.y);
        blend *= EdgeFactor(uv.y, EdgeBlendWidth.z);
        blend *= EdgeFactor(1.0 - uv.y, EdgeBlendWidth.w);
        // 램프는 빛의 양(선형)으로 더해져야 한다. 출력 값은 감마 인코딩되어 있으므로
        // 1/감마 제곱을 해야 겹침부에서 두 프로젝터의 빛이 정확히 1 이 된다.
        // (감마를 그대로 곱하면 2.2 에서 겹침 중앙 밝기가 약 7% 로 떨어진다.)
        color *= pow(saturate(blend), 1.0 / max(EdgeBlendParams.x, 1e-3));
    }

    // 기울거나 휜 외곽선의 계단을 줄인다. 화면에 꽉 찬 상태에서는 가장자리 픽셀도 1 이라 그대로다.
    float2 border = saturate(min(uv, 1.0 - uv) / max(uvWidth, 1e-6) + 0.5);
    color *= border.x * border.y;

    return float4(saturate(color), 1.0);
}
