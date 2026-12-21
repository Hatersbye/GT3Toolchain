# Model Set Tool

A tool to view, edit and build Model Set 1 (GTM1) files used in Gran Turismo 3, Concept and GT4 Prologue JP. 

# Open GTM1

Open a GTM1 magic file. When opened, it allows you to look at and edit model commands, material values, texture sets, callbacks and shapes' (meshes) GIF tags. 
You can also look at the animations if the mesh has morph. 

# Dump Project

This button extracts the models inside the GTM1 file to FBX. It also creates a YAML for configuration. The YAML file includes 'Mode' value of shapes and rendering commands. The textures are dumped to 'Textures' folder and if there are variations they will be dumped to a seperate folder. 

# Rebuild Project

The YAML file will be used here. It will ask to save GTM1 first then load the FBX. Here you can make further edits and use Save As option to save it.

# New from FBX

This is for making from scratch but using the YAML way is far easier. 

# NEEDS TEX1TOOL 