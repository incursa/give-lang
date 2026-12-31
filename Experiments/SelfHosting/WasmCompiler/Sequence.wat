;; The program emitter embeds the body of this leaf function. The private
;; arena and header are shared with DecimalText. Bytes occupy one cell each.
(module
 (memory 1)
 (global $next (mut i32) (i32.const 16))
 (func (param $arg i64) (param $second i64) (param $third i64) (param $operation i64) (result i64)
  (local $op i32) (local $a i32) (local $b i32) (local $c i32)
  (local $p i32) (local $end i32) (local $n i32) (local $units i32)
  (local $i i32) (local $x i32) (local $j i32) (local $size i32)
  (if (i64.gt_u (local.get $arg) (i64.const 0xffffffff)) (then (return (local.get $arg))))
  (if (i64.gt_u (local.get $second) (i64.const 0xffffffff)) (then (return (local.get $second))))
  (if (i64.gt_u (local.get $third) (i64.const 0xffffffff)) (then (return (local.get $third))))
  (local.set $op (i32.wrap_i64 (local.get $operation)))
  (local.set $a (i32.wrap_i64 (local.get $arg)))
  (local.set $b (i32.wrap_i64 (local.get $second)))
  (local.set $c (i32.wrap_i64 (local.get $third)))
  (block $invalid
   (block $bounds
    (block $overflow
     (block $allocate
      ;; 0 scalar, 1 byte
      (if (i32.eqz (local.get $op)) (then
       (br_if $bounds (i32.gt_u (local.get $a) (i32.const 1114111)))
       (br_if $bounds (i32.lt_u (i32.sub (local.get $a) (i32.const 55296)) (i32.const 2048)))))
      (if (i32.lt_u (local.get $op) (i32.const 2)) (then
       (if (local.get $op) (then (br_if $overflow (i32.gt_u (local.get $a) (i32.const 255)))))
       (local.set $n (i32.const 1))
       (br $allocate)))
      (local.set $n (i32.load offset=4 (local.get $a)))
      ;; 2 concatenate, 3 replace, 4 ByteAt, 5 UTF-8, 6 hex
      (if (i32.eq (local.get $op) (i32.const 2)) (then
       (local.set $n (i32.add (local.get $n) (i32.load offset=4 (local.get $b))))
       (br $allocate)))
      (if (i32.le_u (local.get $op) (i32.const 4)) (then
       (br_if $invalid (i32.ge_u (local.get $b) (local.get $n)))
       (if (i32.eq (local.get $op) (i32.const 4)) (then
        (return (i64.load32_u offset=8 (i32.add (local.get $a) (i32.shl (local.get $b) (i32.const 2)))))))
       (br_if $overflow (i32.gt_u (local.get $c) (i32.const 255)))
       (br $allocate)))
      (if (i32.eq (local.get $op) (i32.const 5)) (then
       (local.set $n (i32.shl (local.get $n) (i32.const 2)))
       (br $allocate)))
      (if (i32.eq (local.get $op) (i32.const 6)) (then
       (br_if $invalid (i32.and (local.get $n) (i32.const 1)))
       (local.set $n (i32.shr_u (local.get $n) (i32.const 1)))
       (br $allocate)))
      ;; 7 Slice uses a count. 8..11 range flags mark end-relative operands.
      (if (i32.eq (local.get $op) (i32.const 7)) (then
       (br_if $invalid (i32.gt_u (local.get $b) (local.get $n)))
       (br_if $invalid (i32.gt_u (local.get $c) (i32.sub (local.get $n) (local.get $b))))
       (local.set $n (local.get $c))
       (br $allocate)))
      (if (i32.and (local.get $op) (i32.const 1)) (then (local.set $b (i32.sub (local.get $n) (local.get $b)))))
      (if (i32.and (local.get $op) (i32.const 2)) (then (local.set $c (i32.sub (local.get $n) (local.get $c)))))
      (br_if $bounds (i32.gt_u (local.get $c) (local.get $n)))
      (br_if $bounds (i32.gt_u (local.get $b) (local.get $c)))
      (local.set $n (i32.sub (local.get $c) (local.get $b))))
     (local.set $p (global.get $next))
     (local.set $end (i32.add (local.get $p)
       (i32.and (i32.add (i32.const 23) (i32.shl (local.get $n) (i32.const 2))) (i32.const -16))))
     (if (i32.le_u (local.get $end) (local.get $p)) (then unreachable))
     (local.set $size (i32.add (i32.const 1) (i32.shr_u (i32.sub (local.get $end) (i32.const 1)) (i32.const 16))))
     (if (i32.gt_u (local.get $size) (memory.size)) (then
      (if (i32.eq (memory.grow (i32.sub (local.get $size) (memory.size))) (i32.const -1)) (then unreachable))))
     (global.set $next (local.get $end))
     (local.set $end (i32.add (local.get $p) (i32.const 8)))
     (block $finish
      (if (i32.lt_u (local.get $op) (i32.const 2)) (then
       (i32.store (local.get $end) (local.get $a))
       (local.set $units (i32.add (i32.const 1) (i32.gt_u (local.get $a) (i32.const 65535))))
       (br $finish)))
      (if (i32.le_u (local.get $op) (i32.const 3)) (then
       (local.set $size (i32.shl (i32.load offset=4 (local.get $a)) (i32.const 2)))
       (memory.copy (local.get $end) (i32.add (local.get $a) (i32.const 8)) (local.get $size))
       (local.set $units (i32.load (local.get $a)))
       (if (i32.eq (local.get $op) (i32.const 3)) (then
        (i32.store (i32.add (local.get $end) (i32.shl (local.get $b) (i32.const 2))) (local.get $c))
        (br $finish)))
       (memory.copy (i32.add (local.get $end) (local.get $size)) (i32.add (local.get $b) (i32.const 8))
        (i32.shl (i32.load offset=4 (local.get $b)) (i32.const 2)))
       (local.set $units (i32.add (local.get $units) (i32.load (local.get $b))))
       (br $finish)))
      (local.set $size (i32.load offset=4 (local.get $a)))
      (if (i32.ge_u (local.get $op) (i32.const 7)) (then
       (local.set $i (local.get $b))
       (local.set $size (i32.add (local.get $i) (local.get $n)))))
      (loop $read
       (if (i32.eq (local.get $i) (local.get $size)) (then
        (local.set $n (local.get $j))
        (br $finish)))
       (local.set $x (i32.load offset=8 (i32.add (local.get $a) (i32.shl (local.get $i) (i32.const 2)))))
       (local.set $i (i32.add (local.get $i) (i32.const 1)))
       (if (i32.eq (local.get $op) (i32.const 6)) (then
        (if (i32.lt_u (i32.sub (local.get $x) (i32.const 48)) (i32.const 10))
         (then (local.set $x (i32.sub (local.get $x) (i32.const 48))))
         (else
          (local.set $x (i32.sub (i32.or (local.get $x) (i32.const 32)) (i32.const 97)))
          (br_if $invalid (i32.ge_u (local.get $x) (i32.const 6)))
          (local.set $x (i32.add (local.get $x) (i32.const 10)))))
        (if (i32.and (local.get $i) (i32.const 1)) (then
         (local.set $c (i32.shl (local.get $x) (i32.const 4))) (br $read)))
        (local.set $x (i32.or (local.get $c) (local.get $x)))))
       (if (i32.eq (local.get $op) (i32.const 5)) (then
        (local.set $c (i32.add (i32.gt_u (local.get $x) (i32.const 127))
         (i32.add (i32.gt_u (local.get $x) (i32.const 2047)) (i32.gt_u (local.get $x) (i32.const 65535)))))
        (local.set $j (i32.add (local.get $j) (local.get $c)))
        (local.set $units (i32.add (local.get $units) (local.get $c)))
        (local.set $b (local.get $j))
        (if (local.get $c) (then
         (loop $encode
          (i32.store (i32.add (local.get $end) (i32.shl (local.get $b) (i32.const 2)))
           (i32.or (i32.const 128) (i32.and (local.get $x) (i32.const 63))))
          (local.set $x (i32.shr_u (local.get $x) (i32.const 6)))
          (local.set $b (i32.sub (local.get $b) (i32.const 1)))
          (br_if $encode (i32.ne (local.get $b) (i32.sub (local.get $j) (local.get $c)))))
         (local.set $x (i32.or (local.get $x) (i32.sub (i32.const 256) (i32.shr_u (i32.const 128) (local.get $c))))))))
        (else (local.set $b (local.get $j))))
       (i32.store (i32.add (local.get $end) (i32.shl (local.get $b) (i32.const 2))) (local.get $x))
       (local.set $j (i32.add (local.get $j) (i32.const 1)))
       (local.set $units (i32.add (local.get $units) (i32.add (i32.const 1) (i32.gt_u (local.get $x) (i32.const 65535)))))
       (br $read)))
     (br_if $invalid (i32.gt_u (local.get $units) (i32.const 1048576)))
     (i32.store (local.get $p) (local.get $units))
     (i32.store offset=4 (local.get $p) (local.get $n))
     (return (i64.extend_i32_u (local.get $p))))
    (return (i64.const 0x100000000)))
   (return (i64.const 0x300000000)))
  (i64.const 0x500000000)))