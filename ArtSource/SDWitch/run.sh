#!/bin/bash
# 모델 생성 + FBX 내보내기 + 미리보기: run.sh <미리보기 폴더>
B="/c/Program Files/Blender Foundation/Blender 3.3/blender.exe"; D="S:/UnityProject/ProjectWS"; H="$D/ArtSource/SDWitch"; F="Error|error|line [0-9]"
"$B" -b --factory-startup -P "$H/build_character.py" -- "$D/Assets/Graphics/Character/CharBase/CharBase_01.fbx" "$H" "$D/Assets/Graphics/Character/SDWitch" 2>&1 | grep -E "TRIS|$F"
"$B" -b "$H/SDWitch.blend" -P "$H/render_preview.py" -- "$1/pvA" front right back left 2>&1 | grep -E "$F" &
"$B" -b "$H/SDWitch.blend" -P "$H/render_preview.py" -- "$1/pvB" q1 q2 face low 2>&1 | grep -E "$F" &
wait
