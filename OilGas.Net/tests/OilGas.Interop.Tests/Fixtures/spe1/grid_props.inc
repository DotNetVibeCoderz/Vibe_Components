-- Included property file: repeat counts and EQUALS/BOX syntax
PERMX
   100*500 100*50 100*200 /
PERMY
   100*500 100*50 100*200 /
PERMZ
   100*500 100*50 100*200 /
MULTIPLY
  'PERMZ' 0.1 / -- kv/kh = 0.1 over the whole grid
/
PORO
   300*0.3 /
BOX
  1 10 1 10 2 2 /
NTG
   100*1 /
ENDBOX
EQUALS
  'NTG' 1.0 1 10 1 10 1 1 /
  'NTG' 1.0 1 10 1 10 3 3 /
/
