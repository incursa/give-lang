;; Unicode 17 cluster rules from ConsolePortable/text.js. The data prefix
;; contains pairs of little-endian i32 (first scalar, property flags).
(module
  (import "give" "CodePointCount" (func $size (param externref) (result i32 i32)))
  (import "give" "CodePointAt" (func $at (param externref i32) (result i32 i32)))
  (import "give" "CodePointRange" (func $range (param externref i32 i32) (result i32 externref)))
  (memory 1)
  ;; mode 0 counts, 1 measures, 2 selects. Return status, integer, text.
  (func (param $s externref) (param $index i32) (param $mode i32) (param $rows i32)
        (result i32 i32 externref)
    (local $n i32) (local $i i32) (local $start i32) (local $count i32) (local $width i32)
    (local $lo i32) (local $hi i32) (local $mid i32) (local $cp i32) (local $bits i32)
    (local $g i32) (local $last i32) (local $incb i32) (local $indic i32)
    (local $regional i32) (local $joined i32) (local $pict i32) (local $emoji i32)
    (local $visible i32) (local $wide i32) (local $presentation i32)
    (local $status i32) (local $part externref)
    (block $fail
      (call $size (local.get $s)) local.set $n local.tee $status br_if $fail
      (loop $next
        (if (i32.lt_u (local.get $i) (local.get $n)) (then
          (call $at (local.get $s) (local.get $i)) local.set $cp local.tee $status br_if $fail
          (if (i32.and (i32.eq (local.get $mode) (i32.const 1))
                (i32.or (i32.lt_u (local.get $cp) (i32.const 32))
                        (i32.le_u (i32.sub (local.get $cp) (i32.const 127)) (i32.const 32))))
            (then (local.set $status (i32.const 5)) br $fail))
          (local.set $lo (i32.const 0))
          (local.set $hi (local.get $rows))
          (loop $search
            (local.set $mid (i32.shr_u (i32.add (local.get $lo) (local.get $hi)) (i32.const 1)))
            (if (i32.le_u (i32.load (i32.shl (local.get $mid) (i32.const 3))) (local.get $cp))
              (then (local.set $lo (local.get $mid))) (else (local.set $hi (local.get $mid))))
            (br_if $search (i32.gt_u (i32.sub (local.get $hi) (local.get $lo)) (i32.const 1))))
          (local.set $bits (i32.load offset=4 (i32.shl (local.get $lo) (i32.const 3))))
          (local.set $g (i32.and (local.get $bits) (i32.const 31)))
          (local.set $incb (i32.and (i32.shr_u (local.get $bits) (i32.const 5)) (i32.const 3)))))
        (block $extend
          (block $finish
            (br_if $finish (i32.eq (local.get $i) (local.get $n)))
            (br_if $extend (i32.eqz (local.get $i)))
            ;; CR LF, controls, Hangul
            (br_if $extend (i32.and (i32.eq (local.get $last) (i32.const 2)) (i32.eq (local.get $g) (i32.const 5))))
            (br_if $finish (i32.and (i32.shr_u (i32.const 38) (local.get $last)) (i32.const 1)))
            (br_if $finish (i32.and (i32.shr_u (i32.const 38) (local.get $g)) (i32.const 1)))
            (br_if $extend (i32.and (i32.eq (local.get $last) (i32.const 4))
              (i32.shr_u (i32.const 720) (local.get $g))))
            (br_if $extend (i32.and (i32.or (i32.eq (local.get $last) (i32.const 6)) (i32.eq (local.get $last) (i32.const 9)))
              (i32.or (i32.eq (local.get $g) (i32.const 9)) (i32.eq (local.get $g) (i32.const 8)))))
            (br_if $extend (i32.and (i32.or (i32.eq (local.get $last) (i32.const 7)) (i32.eq (local.get $last) (i32.const 8)))
              (i32.eq (local.get $g) (i32.const 8))))
            ;; Extend, ZWJ, spacing marks, prepend, Indic, pictographs and flags
            (br_if $extend (i32.and (i32.shr_u (i32.const 132104) (local.get $g)) (i32.const 1)))
            (br_if $extend (i32.eq (local.get $last) (i32.const 11)))
            (br_if $extend (i32.and (i32.eq (local.get $indic) (i32.const 3)) (i32.eq (local.get $incb) (i32.const 1))))
            (br_if $extend (i32.and (local.get $joined) (local.get $bits)))
            (br_if $extend (i32.and (local.get $regional) (i32.eq (local.get $g) (i32.const 12)))))
          (if (local.get $i) (then
            (if (i32.and (i32.eq (local.get $mode) (i32.const 2)) (i32.eq (local.get $count) (local.get $index)))
              (then
                (call $range (local.get $s) (local.get $start) (local.get $i)) local.set $part
                i32.const 0 local.get $part return))
            (local.set $count (i32.add (local.get $count) (i32.const 1)))
            (if (local.get $visible) (then
              (local.set $width (i32.add (local.get $width)
                (select (i32.const 2) (i32.const 1) (i32.or (local.get $wide) (local.get $presentation)))))))))
          (if (i32.eq (local.get $i) (local.get $n)) (then
            (if (i32.eq (local.get $mode) (i32.const 2)) (then (local.set $status (i32.const 3)) br $fail))
            i32.const 0 (select (local.get $width) (local.get $count) (local.get $mode)) ref.null extern return))
          (local.set $start (local.get $i))
          i32.const 0 local.tee $indic local.tee $pict local.tee $visible local.tee $wide local.tee $presentation local.set $emoji)
        (local.set $last (local.get $g))
        (local.set $regional (i32.and (i32.eqz (local.get $regional)) (i32.eq (local.get $g) (i32.const 12))))
        (if (i32.ne (local.get $incb) (i32.const 2)) (then
          (local.set $indic (select (local.get $incb) (i32.const 0)
            (i32.or (local.get $indic) (i32.eq (local.get $incb) (i32.const 1)))))))
        (local.set $joined (select (local.get $pict) (i32.const 0) (i32.eq (local.get $g) (i32.const 17))))
        (local.set $pict (i32.or (i32.and (local.get $bits) (i32.const 128))
          (select (local.get $pict) (i32.const 0) (i32.eq (local.get $g) (i32.const 3)))))
        (if (i32.eqz (i32.and (local.get $bits) (i32.const 1024))) (then
          (local.set $visible (i32.const 1))
          (local.set $wide (i32.or (local.get $wide) (i32.and (local.get $bits) (i32.const 256))))
          (local.set $presentation (i32.or (local.get $presentation) (i32.and (local.get $bits) (i32.const 512))))))
        (if (local.get $emoji) (then
          (if (i32.or (i32.eq (local.get $cp) (i32.const 65039)) (i32.eq (local.get $cp) (i32.const 8419)))
            (then (local.set $presentation (i32.const 1))))))
        (if (i32.eq (local.get $cp) (i32.const 65038)) (then (local.set $presentation (i32.const 0))))
        (local.set $emoji (i32.or (local.get $emoji) (i32.and (local.get $bits) (i32.const 2048))))
        (local.set $i (i32.add (local.get $i) (i32.const 1))) br $next))
    local.get $status i32.const 0 ref.null extern))
