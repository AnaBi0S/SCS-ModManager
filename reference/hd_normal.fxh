// bumps: the original ones plus the same layers as the colour.
float3 hdNormal( sampler2D tex, float2 uv )
{
	float2 dx = ddx( uv );
	float2 dy = ddy( uv );
	float zoom = hdZoom( uv );
	float3 n = 2.0 * tex2D( tex, uv ).agb - 1.0;
	float2 e = saturate( zoom - 0.7 ) * ( 2.0 * tex2Dgrad( tex, frac( uv * 5.0 + 0.13 * 5.0 ), dx * 5.0, dy * 5.0 ).ag - 1.0 );
	e += saturate( zoom - 2.9 ) * ( 2.0 * tex2Dgrad( tex, frac( uv * 23.0 + 0.59 * 23.0 ), dx * 23.0, dy * 23.0 ).ag - 1.0 );
	n.xy = HD_RELIEF * ( n.xy + 0.7 * HD_DETAIL * e );
	return n;
}

