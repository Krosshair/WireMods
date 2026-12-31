# Builds icon_bg.png from icon_scene.png, an in-game screenshot at 3440x1440: the hotbar row (without the
# quick slots under it) over an empty stretch of the same scene. The icon shows 521 px of screen.
import os, subprocess
here = os.path.dirname(os.path.abspath(__file__))
slots, graph, last = 6, [], 'bg'
graph.append('[0:v]format=rgb24,split=%d[all]%s' % (slots + 1, ''.join('[s%d]' % i for i in range(slots))))
graph.append('[all]crop=467:467:522:150,scale=521:521:flags=lanczos[bg]')
for i in range(slots):
    x = round(62.5 + i * 93.33)
    graph.append('[s%d]crop=85:85:%d:59[c%d]' % (i, x, i))
    graph.append('[%s][c%d]overlay=%d:20[o%d]' % (last, i, x - 29, i))
    last = 'o%d' % i
subprocess.check_call(['ffmpeg', '-v', 'error', '-y', '-i', here + '/icon_scene.png', '-filter_complex', ';'.join(graph),
                       '-map', '[%s]' % last, '-frames:v', '1', here + '/icon_bg.png'])
