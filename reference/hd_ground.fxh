//===========================================================
// HD GROUND settings. Edited by ground_mod.cmd
//===========================================================
#define HD_SHARPEN 0.35
#define HD_CONTRAST 0.25
#define HD_DETAIL 0.80
#define HD_RELIEF 0.90
#define HD_SATURATION 1.05
#define HD_BRIGHTNESS 1.03
#define HD_TEST 0

// how many times (log2) a texel of the 2048 ground texture is bigger than a screen pixel.
float hdZoom( float2 uv )
{
	float2 dx = ddx( uv );
	float2 dy = ddy( uv );
	return -0.5 * log2( max( dot( dx, dx ), dot( dy, dy ) ) * 4194304.0 + 0.0000001 );
}

// the same ground texture repeated "scale" times: brightness difference from its own blur.
float hdLayer( sampler2D tex, float2 uv, float scale, float2 dx, float2 dy )
{
	float3 lum = float3( 0.30, 0.59, 0.11 );
	float2 p = frac( uv * scale );
	float a = dot( tex2Dgrad( tex, p, dx * scale, dy * scale ).rgb, lum ) + 0.03;
	float b = dot( tex2Dgrad( tex, p, dx * scale * 7.0, dy * scale * 7.0 ).rgb, lum ) + 0.03;
	return clamp( a / b - 1.0, -0.6, 0.9 );
}

// ground colour: sharpened base plus layers of its own texture that fade in while zooming. uv spans one map block.
float3 hdGround( sampler2D tex, float2 uv )
{
	float3 lum = float3( 0.30, 0.59, 0.11 );
	float2 dx = ddx( uv );
	float2 dy = ddy( uv );
	float zoom = hdZoom( uv );
	float magnify = max( zoom, 0.0 );

	float3 c = tex2D( tex, uv ).rgb;
	float3 fine = tex2Dbias( tex, float4( uv, 0.0, 1.5 + magnify ) ).rgb;
	float3 wide = tex2Dbias( tex, float4( uv, 0.0, 4.0 + magnify ) ).rgb;
	float y = dot( c, lum ) + 0.002;
	float yFine = dot( fine, lum ) + 0.002;
	float yWide = dot( wide, lum ) + 0.002;
	float ySharp = y + HD_SHARPEN * saturate( 1.0 - 0.5 * magnify ) * ( y - yFine ) + HD_CONTRAST * ( yFine - yWide );
	c *= clamp( ySharp / y, 0.45, 1.8 );

	// close up the base is only big soft texels: soften the blocks and let the layers draw the detail.
	c = lerp( c, fine, 0.6 * saturate( magnify - 1.0 ) );
	float d = saturate( zoom + 0.3 ) * hdLayer( tex, uv.yx + 0.37, 2.0, dx.yx, dy.yx );
	d += saturate( zoom - 0.7 ) * hdLayer( tex, uv + 0.13, 5.0, dx, dy );
	d += saturate( zoom - 1.8 ) * hdLayer( tex, uv.yx + 0.71, 11.0, dx.yx, dy.yx );
	d += saturate( zoom - 2.9 ) * hdLayer( tex, uv + 0.59, 23.0, dx, dy );
	c *= clamp( 1.0 + HD_DETAIL * d, 0.25, 2.2 );

	float grey = dot( c, lum );
#if HD_TEST == 1
	return float3( 0.2, 0.5, 2.0 ) * grey;
#else
	return max( lerp( float3( grey, grey, grey ), c, HD_SATURATION ) * HD_BRIGHTNESS, 0.0 );
#endif
}

