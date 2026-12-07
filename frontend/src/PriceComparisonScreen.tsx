import React, { useRef, useState } from 'react';
import {
  Linking,
  Modal,
  Pressable,
  ScrollView,
  Text,
  TextInput,
  View,
} from 'react-native';
import { SafeAreaView } from 'react-native-safe-area-context';
import { request } from './api';
import { s } from './styles';

type Offer = {
  store: string;
  storeAddress: string;
  product: string;
  price: number;
  quantity: number;
  unit: 'kg' | 'l' | 'pc';
  unitPrice: number;
  observedOn: string;
  sourceUrl: string | null;
};
type Comparison = {
  city: string;
  isPartial: boolean;
  items: {
    itemId: string;
    ingredient: string;
    status: string;
    offers: Offer[];
  }[];
};
const units = { kg: 'кг', l: 'л', pc: 'шт' };
const money = (amount: number) =>
  amount.toLocaleString('ru-RU', { maximumFractionDigits: 2 }) + ' ₽';
const date = (value: string) => value.split('-').reverse().join('.');

export default function PriceComparisonScreen({
  onClose,
}: {
  onClose: () => void;
}) {
  const [city, setCity] = useState('');
  const [result, setResult] = useState<Comparison>();
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');
  const latest = useRef(0);

  async function compare() {
    if (city.trim().length < 2 || loading) return;
    const attempt = ++latest.current;
    setError('');
    setResult(undefined);
    setLoading(true);
    try {
      const data = await request<Comparison>(
        '/shopping/prices?city=' + encodeURIComponent(city.trim()),
      );
      if (attempt === latest.current) setResult(data);
    } catch (e) {
      if (attempt === latest.current) setError((e as Error).message);
    } finally {
      if (attempt === latest.current) setLoading(false);
    }
  }

  return (
    <Modal visible animationType="slide" onRequestClose={onClose}>
      <SafeAreaView style={s.screen}>
        <View style={s.modalBar}>
          <Pressable onPress={onClose} accessibilityRole="button">
            <Text style={s.link}>‹ Назад</Text>
          </Pressable>
          <Text style={s.modalTitle}>Сравнение цен</Text>
          <View />
        </View>
        <ScrollView
          contentContainerStyle={s.content}
          keyboardShouldPersistTaps="handled"
        >
          <Text style={s.label}>Город</Text>
          <TextInput
            value={city}
            onChangeText={value => {
              setCity(value);
              setResult(undefined);
              setError('');
              latest.current++;
              setLoading(false);
            }}
            style={s.input}
            accessibilityLabel="Город для сравнения цен"
            placeholder="Например, Екатеринбург"
            maxLength={80}
            returnKeyType="search"
            onSubmitEditing={compare}
          />
          <Pressable
            onPress={compare}
            accessibilityRole="button"
            disabled={loading || city.trim().length < 2}
            style={[
              s.button,
              (loading || city.trim().length < 2) && s.disabled,
            ]}
          >
            <Text style={s.buttonText}>
              {loading ? 'Ищем цены…' : 'Найти цены'}
            </Text>
          </Pressable>
          <View style={s.tinySpace} />
          <Text style={s.muted}>
            Цены из чеков и с ценников за последние 90 дней. Наличие и цена
            сегодня могут отличаться.
          </Text>
          <Pressable
            accessibilityRole="link"
            onPress={() =>
              Linking.openURL('https://prices.openfoodfacts.org/').catch(() =>
                setError('Не удалось открыть источник.'),
              )
            }
          >
            <Text style={s.link}>
              Источник цен — Open Food Facts / Open Prices
            </Text>
          </Pressable>
          {error ? (
            <Text style={[s.text, s.danger]} accessibilityLiveRegion="polite">
              {error}
            </Text>
          ) : null}
          <View style={s.tinySpace} />
          {result && (
            <>
              <Text style={s.h2}>{result.city}</Text>
              {result.isPartial && (
                <Text style={s.muted}>Показана часть наблюдений.</Text>
              )}
              {result.items.length === 0 && (
                <Text style={s.muted}>Добавьте продукты в список покупок.</Text>
              )}
              {result.items.map(item => (
                <View style={s.panel} key={item.itemId}>
                  <Text style={s.h3}>{item.ingredient}</Text>
                  {item.offers.length === 0 && (
                    <Text style={s.muted}>
                      {item.status === 'unsupported'
                        ? 'Для этого продукта или единицы измерения сравнение пока недоступно.'
                        : 'Для этого города не нашли подходящих цен.'}
                    </Text>
                  )}
                  {item.offers.map((offer, index) => (
                    <View key={index} style={s.ingredient}>
                      <View style={s.flex}>
                        <Text style={s.text}>{offer.store}</Text>
                        <Text style={s.muted}>{offer.storeAddress}</Text>
                        <Text style={s.muted}>
                          {offer.product} · {date(offer.observedOn)}
                        </Text>
                        <Text style={s.muted}>
                          {money(offer.price)} за{' '}
                          {offer.quantity.toLocaleString('ru-RU')}{' '}
                          {units[offer.unit]}
                        </Text>
                        {offer.sourceUrl && (
                          <Pressable
                            accessibilityRole="link"
                            onPress={() => {
                              Linking.openURL(offer.sourceUrl!).catch(() =>
                                setError(
                                  'Не удалось открыть подтверждение цены.',
                                ),
                              );
                            }}
                          >
                            <Text style={s.link}>Подтверждение цены</Text>
                          </Pressable>
                        )}
                      </View>
                      <View>
                        <Text style={s.ingredientCount}>
                          {money(offer.unitPrice)} / {units[offer.unit]}
                        </Text>
                        {index === 0 && (
                          <Text style={s.muted}>Мин. из найденных</Text>
                        )}
                      </View>
                    </View>
                  ))}
                </View>
              ))}
            </>
          )}
        </ScrollView>
      </SafeAreaView>
    </Modal>
  );
}
