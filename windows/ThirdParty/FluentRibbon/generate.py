#!/usr/bin/env python3
"""Convert pinned upstream SVG path artwork to WPF geometry, without a runtime SVG dependency."""
import argparse
import hashlib
import json
from pathlib import Path
import xml.etree.ElementTree as ET

root=Path(__file__).resolve().parent
manifest=json.loads((root/'manifest.json').read_text())
target=root.parent.parent/'src/FileFluss.App/Services/RibbonIconCatalog.Generated.cs'
def lit(s):return json.dumps(s,ensure_ascii=False)
parts=['// Generated from Microsoft Fluent System Icons 1.1.348 (MIT).',
       '// See ThirdParty/FluentRibbon/LICENSE and manifest.json. Do not edit by hand.',
       'using System.Windows.Media;',
       'namespace FileFluss.App.Services;',
       'internal static class RibbonIconCatalog',
       '{',
       '    internal sealed record Artwork(int Size, Geometry Shape, string Tone);',
       '    private sealed record Source(int Size, string Data);',
       '    private static readonly Dictionary<string,Source> Sources=new(StringComparer.Ordinal)',
       '    {']
for name,digest in manifest['assets'].items():
    raw=(root/'icons'/name).read_bytes()
    if hashlib.sha256(raw).hexdigest()!=digest:raise ValueError('Asset checksum mismatch: '+name)
    e=ET.fromstring(raw);size=int(e.attrib['width'])
    assert e.attrib['viewBox']==f'0 0 {size} {size}'
    paths=[]
    for p in e:
        assert p.tag.endswith('}path') and 'd' in p.attrib
        assert set(p.attrib)<= {'d','fill','fill-rule','clip-rule'}
        # Each SVG path has its own fill rule and stays a separate filled geometry.
        paths.append(('F0 ' if p.attrib.get('fill-rule')=='evenodd' else 'F1 ')+p.attrib['d'])
    parts.append('        ['+lit(name)+']=new('+str(size)+','+lit('|'.join(paths))+'),')
parts.extend(['    };','    private static readonly Dictionary<string,(string Small,string Large,string Tone)> Commands=new(StringComparer.Ordinal)','    {'])
for key,v in manifest['commands'].items():
    assert v['small'] in manifest['assets'] and v['large'] in manifest['assets']
    parts.append('        ['+lit(key)+']=('+','.join(lit(v[k]) for k in ('small','large','tone'))+'),')
parts.extend(['    };','    internal static IReadOnlyCollection<string> Keys=>Commands.Keys;',
              '    private static readonly Dictionary<(string,bool),Artwork> Cache=new();',
              '    internal static Artwork Get(string key,bool large)',
              '    {',
              '        lock(Cache)',
              '        {',
              '            if(Cache.TryGetValue((key,large),out var art))return art;',
              '            var command=Commands[key];',
              '            var src=Sources[large?command.Large:command.Small];',
              "            // Union independent paths, preserving the original fill rules.",
              '            Geometry shape=Geometry.Empty;',
              "            foreach(var path in src.Data.Split('|'))",
              '            {',
              '                var g=Geometry.Parse(path);',
              '                shape=shape==Geometry.Empty?g:new CombinedGeometry(GeometryCombineMode.Union,shape,g);',
              '            }',
              '            shape.Freeze();',
              '            return Cache[(key,large)]=new(src.Size,shape,command.Tone);',
              '        }',
              '    }',
              '}',''])
data='\n'.join(parts)
ap=argparse.ArgumentParser();ap.add_argument('--check',action='store_true');args=ap.parse_args()
if args.check:
    if not target.exists() or target.read_text()!=data:raise SystemExit('Generated ribbon assets are stale')
    print(f'PASS: {len(manifest["commands"])} commands, {len(manifest["assets"])} pinned Fluent SVG assets')
else:target.write_text(data)
