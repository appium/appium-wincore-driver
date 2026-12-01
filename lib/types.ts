type Enumerate<N extends number, Acc extends number[] = []> = Acc['length'] extends N
  ? Acc[number]
  : Enumerate<N, [...Acc, Acc['length']]>;

type IntRange<F extends number, T extends number> = Exclude<Enumerate<T>, Enumerate<F>> | T;

type AllFlagsValue<N extends number, A extends any[] = []> = [N] extends [Partial<A>['length']]
  ? A['length']
  : UnionFlags<N, [0, ...A, ...A]>;
type UnionFlags<N extends number, A extends any[] = []> = IntRange<0, AllFlagsValue<N, A>>;

export type Enum<T> = T[keyof T];
export type FlagsEnum<T> = Enum<T> extends number ? UnionFlags<Enum<T>> : never;
