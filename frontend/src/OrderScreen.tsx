import React, { useEffect, useRef, useState } from 'react';
import {
  Alert,
  AppState,
  Linking,
  Modal,
  Pressable,
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  View,
} from 'react-native';
import { SafeAreaView } from 'react-native-safe-area-context';
import { request, Shopping } from './api';
import { s } from './styles';

type Mode = 'demo' | 'yookassa-test' | 'live';
type Order = {
  id: string;
  mode: Mode;
  items: { name: string; packs: number; packLabel: string; total: number }[];
  recipient: { name: string; address: string; phone: string };
  unavailable: string[];
  goodsTotal: number;
  deliveryFee: number | null;
  total: number | null;
  paymentStatus: string;
  paymentUrl: string | null;
  deliveryStatus: string;
  quoteValidUntil: string | null;
  dispatchedAt: string | null;
  cancelled: boolean;
  createdAt: string;
};
type Page = 'new' | 'history';
type Action =
  | 'quote'
  | 'payment'
  | 'demo-payment'
  | 'dispatch'
  | 'sync'
  | 'cancel';
const paymentLabels: Record<string, string> = {
  not_started: 'Не оплачен',
  starting: 'Платёж создаётся',
  pending: 'Ожидает оплаты',
  waiting_for_capture: 'Банк обрабатывает платёж',
  succeeded: 'Оплачен',
  canceled: 'Оплата отменена',
};
const deliveryLabels: Record<string, string> = {
  draft: 'Доставка не рассчитана',
  new: 'Рассчитываем доставку',
  estimating: 'Рассчитываем доставку',
  estimating_failed: 'Не удалось рассчитать доставку',
  ready_for_approval: 'Доставка рассчитана',
  accepted: 'Доставка подтверждена',
  performer_lookup: 'Ищем курьера',
  performer_draft: 'Ищем курьера',
  performer_found: 'Курьер назначен',
  performer_not_found: 'Курьер не найден',
  pickup_arrived: 'Курьер у продавца',
  ready_for_pickup_confirmation: 'Курьер у продавца',
  pickuped: 'Заказ в пути',
  delivery_arrived: 'Курьер у получателя',
  ready_for_delivery_confirmation: 'Курьер у получателя',
  delivered: 'Доставлен',
  delivered_finish: 'Доставлен',
  returning: 'Заказ возвращается',
  return_arrived: 'Заказ возвращается',
  ready_for_return_confirmation: 'Заказ возвращается',
  returned: 'Возвращён продавцу',
  returned_finish: 'Возвращён продавцу',
  failed: 'Доставка не состоялась',
};
const styles = StyleSheet.create({ action: { marginTop: 10 } });

function money(kopecks: number) {
  return (
    (kopecks / 100).toLocaleString('ru-RU', {
      minimumFractionDigits: 2,
      maximumFractionDigits: 2,
    }) + ' ₽'
  );
}
function deliveryLabel(status: string) {
  return (
    deliveryLabels[status] ||
    (status.startsWith('cancelled')
      ? 'Доставка отменена'
      : 'Статус доставки уточняется')
  );
}
function Button({
  title,
  onPress,
  busy,
  secondary,
}: {
  title: string;
  onPress: () => void;
  busy?: boolean;
  secondary?: boolean;
}) {
  return (
    <Pressable
      accessibilityRole="button"
      onPress={onPress}
      disabled={busy}
      style={[
        s.button,
        secondary && s.secondary,
        busy && s.disabled,
        styles.action,
      ]}
    >
      <Text style={[s.buttonText, secondary && s.secondaryText]}>{title}</Text>
    </Pressable>
  );
}
function Field({
  label,
  value,
  onChange,
  limit,
  phone,
}: {
  label: string;
  value: string;
  onChange: (value: string) => void;
  limit: number;
  phone?: boolean;
}) {
  return (
    <View>
      <Text style={s.label}>{label}</Text>
      <TextInput
        accessibilityLabel={label}
        value={value}
        onChangeText={onChange}
        maxLength={limit}
        keyboardType={phone ? 'phone-pad' : 'default'}
        style={s.input}
      />
    </View>
  );
}

export default function OrderScreen({
  page,
  shopping,
  customer,
  onClose,
}: {
  page: Page;
  shopping: Shopping | null;
  customer: string;
  onClose: () => void;
}) {
  const [mode, setMode] = useState<Mode>();
  const [history, setHistory] = useState<Order[]>([]);
  const [order, setOrder] = useState<Order>();
  const [name, setName] = useState(customer);
  const [phone, setPhone] = useState('');
  const [address, setAddress] = useState('');
  const [comment, setComment] = useState('');
  const [partial, setPartial] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [now, setNow] = useState(Date.now);
  const pending = useRef(false);
  const openedPayment = useRef<string | null>(null);
  const key = useRef(
    Date.now().toString(36) + '-' + Math.random().toString(36).slice(2, 14),
  );

  useEffect(() => {
    let active = true;
    request<{ mode: Mode }>('/orders/options')
      .then(result => {
        if (active) setMode(result.mode);
      })
      .catch(e => {
        if (active) setError(e.message);
      });
    if (page === 'history') {
      request<Order[]>('/orders')
        .then(result => {
          if (active) setHistory(result);
        })
        .catch(e => {
          if (active) setError(e.message);
        });
    }
    return () => {
      active = false;
    };
  }, [page]);

  useEffect(() => {
    if (!order?.quoteValidUntil) return;
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, [order?.quoteValidUntil]);

  useEffect(() => {
    if (!order || order.paymentStatus !== 'pending' || order.mode === 'demo')
      return;
    const refresh = () => {
      if (openedPayment.current !== order.id) return;
      openedPayment.current = null;
      request<Order>('/orders/' + order.id + '/sync', 'POST')
        .then(next =>
          setOrder(current =>
            current?.id === next.id && current.paymentStatus === 'pending'
              ? next
              : current,
          ),
        )
        .catch(e => setError(e.message));
    };
    const state = AppState.addEventListener('change', value => {
      if (value === 'active') refresh();
    });
    const link = Linking.addEventListener('url', event => {
      if (event.url === 'recipefinder://payment-return') refresh();
    });
    return () => {
      state.remove();
      link.remove();
    };
  }, [order]);

  async function run(action: () => Promise<void>) {
    if (pending.current) return;
    pending.current = true;
    setBusy(true);
    setError('');
    try {
      await action();
    } catch (e) {
      setError((e as Error).message);
    } finally {
      pending.current = false;
      setBusy(false);
    }
  }
  function change(action: Action, body?: unknown) {
    if (!order) return;
    run(async () => {
      setOrder(
        await request<Order>(
          '/orders/' + order.id + '/' + action,
          'POST',
          body,
        ),
      );
    });
  }
  async function openPayment(next: Order) {
    if (!next.paymentUrl?.startsWith('https://')) {
      throw new Error(
        'Ссылка оплаты пока недоступна. Обнови статус заказа и повтори.',
      );
    }
    openedPayment.current = next.id;
    try {
      await Linking.openURL(next.paymentUrl);
    } catch {
      openedPayment.current = null;
      throw new Error(
        'Не удалось открыть браузер. Нажми «Открыть страницу ЮKassa», чтобы повторить.',
      );
    }
  }
  function pay() {
    if (!order) return;
    run(async () => {
      const next = await request<Order>(
        '/orders/' + order.id + '/payment',
        'POST',
      );
      setOrder(next);
      if (next.mode !== 'demo' && next.paymentStatus === 'pending')
        await openPayment(next);
    });
  }
  function create() {
    if (!shopping) return;
    run(async () => {
      const saved = await request<Order>('/orders', 'POST', {
        requestKey: key.current,
        shoppingVersion: shopping.version,
        name,
        phone,
        address,
        comment: comment || null,
        acceptPartial: partial,
      });
      setOrder(saved);
      setOrder(await request<Order>('/orders/' + saved.id + '/quote', 'POST'));
    });
  }
  const expiry = order?.quoteValidUntil
    ? +new Date(order.quoteValidUntil)
    : null;
  const expired = expiry !== null && expiry <= now;
  const status = order?.paymentStatus;
  const active = order && !order.cancelled && order.mode === mode;
  const canOpenExistingDemo =
    order &&
    mode === 'yookassa-test' &&
    order.mode === 'demo' &&
    !order.cancelled &&
    !order.dispatchedAt &&
    order.deliveryStatus === 'ready_for_approval' &&
    order.total !== null &&
    (status === 'not_started' || status === 'starting' || status === 'pending');
  const demo = (order?.mode ?? mode) === 'demo';
  return (
    <Modal
      visible
      animationType="slide"
      onRequestClose={() => {
        if (!busy) onClose();
      }}
    >
      <SafeAreaView style={s.screen}>
        <View style={s.modalBar}>
          <Pressable
            onPress={onClose}
            disabled={busy}
            accessibilityRole="button"
          >
            <Text style={s.link}>‹ Назад</Text>
          </Pressable>
          <Text style={s.modalTitle}>
            {page === 'history' ? 'Мои заказы' : 'Оформление заказа'}
          </Text>
          <View />
        </View>
        <ScrollView
          contentContainerStyle={s.content}
          keyboardShouldPersistTaps="handled"
        >
          {error ? (
            <Text accessibilityLiveRegion="polite" style={[s.text, s.danger]}>
              {error}
            </Text>
          ) : null}
          {demo ? (
            <Text style={s.muted}>
              Учебный режим. Оплата и доставка имитируются.
            </Text>
          ) : null}
          {(order?.mode ?? mode) === 'yookassa-test' ? (
            <Text style={s.muted}>
              Тестовый магазин ЮKassa. Доставка имитируется.
            </Text>
          ) : null}
          {busy ? (
            <Text accessibilityLiveRegion="polite" style={s.muted}>
              Обновляем заказ…
            </Text>
          ) : null}
          <View style={s.tinySpace} />
          {!order && page === 'new' && (
            <>
              <Text style={s.h2}>Куда доставить</Text>
              <Field
                label="Имя получателя"
                value={name}
                onChange={setName}
                limit={80}
              />
              <Field
                label="Телефон +7"
                value={phone}
                onChange={setPhone}
                limit={24}
                phone
              />
              <Field
                label="Город, улица, дом, квартира"
                value={address}
                onChange={setAddress}
                limit={250}
              />
              <Field
                label="Комментарий курьеру"
                value={comment}
                onChange={setComment}
                limit={200}
              />
              <Pressable
                accessibilityRole="checkbox"
                accessibilityState={{ checked: partial }}
                onPress={() => setPartial(!partial)}
                style={s.shoppingRow}
              >
                <View style={[s.check, partial && s.checked]}>
                  <Text style={s.checkText}>{partial ? '✓' : ''}</Text>
                </View>
                <Text style={[s.text, s.flex]}>
                  Оформить доступные товары, если части продуктов нет
                </Text>
              </Pressable>
              <Button
                title="Рассчитать заказ"
                onPress={create}
                busy={
                  busy ||
                  !mode ||
                  !name.trim() ||
                  !phone.trim() ||
                  !address.trim()
                }
              />
            </>
          )}
          {!order && page === 'history' && (
            <>
              {history.length === 0 && (
                <Text style={s.text}>Заказов пока нет.</Text>
              )}
              {history.map(item => (
                <Pressable
                  key={item.id}
                  accessibilityRole="button"
                  onPress={() => setOrder(item)}
                  style={s.panel}
                >
                  <Text style={s.h3}>
                    Заказ #{item.id.slice(-6).toUpperCase()}
                  </Text>
                  <Text style={s.text}>
                    {item.cancelled
                      ? 'Отменён'
                      : paymentLabels[item.paymentStatus]}{' '}
                    · {money(item.total ?? item.goodsTotal)}
                  </Text>
                  <Text style={s.muted}>
                    {new Date(item.createdAt).toLocaleString('ru-RU')}
                  </Text>
                </Pressable>
              ))}
            </>
          )}
          {order && (
            <>
              <Text style={s.h2}>
                Заказ #{order.id.slice(-6).toUpperCase()}
              </Text>
              <Text style={s.text}>
                {order.cancelled
                  ? 'Отменён'
                  : paymentLabels[order.paymentStatus]}
              </Text>
              {!!order.dispatchedAt && (
                <Text style={s.muted}>
                  {deliveryLabel(order.deliveryStatus)}
                </Text>
              )}
              <Text style={s.muted}>{order.recipient.address}</Text>
              <View style={s.space} />
              <View style={s.panel}>
                {order.items.map((item, index) => (
                  <View style={s.shoppingRow} key={index}>
                    <View style={s.flex}>
                      <Text style={s.text}>{item.name}</Text>
                      <Text style={s.muted}>
                        {item.packs} × {item.packLabel}
                      </Text>
                    </View>
                    <Text style={s.ingredientCount}>{money(item.total)}</Text>
                  </View>
                ))}
                <View style={s.tinySpace} />
                <Text style={s.text}>Продукты {money(order.goodsTotal)}</Text>
                <Text style={s.text}>
                  Доставка{' '}
                  {order.deliveryFee !== null
                    ? money(order.deliveryFee)
                    : 'уточняется'}
                </Text>
                {order.total !== null && (
                  <Text style={s.h3}>Итого {money(order.total)}</Text>
                )}
              </View>
              {!!order.unavailable.length && (
                <Text style={s.muted}>
                  Не вошли в заказ · {order.unavailable.join(', ')}
                </Text>
              )}
              {canOpenExistingDemo && (
                <Button
                  title="Оплатить через тестовую ЮKassa"
                  onPress={pay}
                  busy={busy}
                />
              )}
              {active && (
                <>
                  {status === 'not_started' && order.deliveryFee === null && (
                    <Button
                      title="Проверить расчёт доставки"
                      onPress={() => change('quote')}
                      busy={busy}
                    />
                  )}
                  {status === 'not_started' &&
                    order.total !== null &&
                    !expired && (
                      <Button
                        title={'Оплатить ' + money(order.total)}
                        onPress={pay}
                        busy={busy}
                      />
                    )}
                  {status === 'starting' && (
                    <Button
                      title="Продолжить создание платежа"
                      onPress={pay}
                      busy={busy}
                    />
                  )}
                  {status === 'pending' && demo && (
                    <>
                      <Button
                        title="Подтвердить тестовую оплату"
                        onPress={() =>
                          change('demo-payment', { approve: true })
                        }
                        busy={busy}
                      />
                      <Button
                        title="Имитировать отказ"
                        secondary
                        onPress={() =>
                          change('demo-payment', { approve: false })
                        }
                        busy={busy}
                      />
                    </>
                  )}
                  {status === 'pending' && order.paymentUrl && (
                    <Button
                      title="Открыть страницу ЮKassa"
                      busy={busy}
                      onPress={() => run(() => openPayment(order))}
                    />
                  )}
                  {status === 'succeeded' &&
                    !order.dispatchedAt &&
                    !expired && (
                      <Button
                        title={
                          order.mode === 'live'
                            ? 'Подтвердить вызов курьера'
                            : 'Отправить в тестовую доставку'
                        }
                        busy={busy}
                        onPress={() =>
                          order.mode === 'live'
                            ? Alert.alert(
                                'Вызвать курьера?',
                                'Яндекс Доставка начнёт поиск курьера на указанный адрес.',
                                [
                                  { text: 'Назад', style: 'cancel' },
                                  {
                                    text: 'Вызвать',
                                    onPress: () => change('dispatch'),
                                  },
                                ],
                              )
                            : change('dispatch')
                        }
                      />
                    )}
                  {expired && !order.dispatchedAt && (
                    <Text style={s.muted}>
                      {status === 'succeeded'
                        ? 'Срок предложения доставки истёк. Свяжитесь с продавцом по этому заказу.'
                        : 'Срок предложения доставки истёк.'}
                    </Text>
                  )}
                  {(status === 'succeeded' ||
                    status === 'pending' ||
                    status === 'waiting_for_capture') && (
                    <Button
                      title="Обновить статус"
                      secondary
                      onPress={() => change('sync')}
                      busy={busy}
                    />
                  )}
                  {(status === 'not_started' || status === 'canceled') && (
                    <Button
                      title="Отменить черновик"
                      secondary
                      onPress={() => change('cancel')}
                      busy={busy}
                    />
                  )}
                </>
              )}
            </>
          )}
        </ScrollView>
      </SafeAreaView>
    </Modal>
  );
}
