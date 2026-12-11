using RecipeFinder.Domain;
using RecipeFinder.Services;
namespace RecipeFinder.Api;
public sealed class PhotoFiles(IConfiguration config, IPersonalStore store)
{
    private string Root => config["Photos:Root"] ?? Path.Combine(AppContext.BaseDirectory,"photos");
    public async Task<Photo> SaveAsync(string actor,IFormFile file,CancellationToken ct)
    {
        if(file.Length is <=0 or > 5*1024*1024)throw new RuleException("Размер фото должен быть от 1 байта до 5 МБ.");
        await using var source=file.OpenReadStream();using var buffer=new MemoryStream();await source.CopyToAsync(buffer,ct);
        var bytes=buffer.ToArray();
        var png=bytes.Length>24&&bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10});
        var jpeg=bytes.Length>4&&bytes[0]==255&&bytes[1]==216&&bytes[2]==255&&bytes[^2]==255&&bytes[^1]==217;
        var webp=bytes.Length>16&&System.Text.Encoding.ASCII.GetString(bytes,0,4)=="RIFF"&&System.Text.Encoding.ASCII.GetString(bytes,8,4)=="WEBP";
        if(!png&&!jpeg&&!webp)throw new RuleException("Выберите фотографию JPEG, PNG или WebP.");
        var type=png?"image/png":jpeg?"image/jpeg":"image/webp";
        if(file.ContentType!=type)throw new RuleException("Тип файла не совпадает с его содержимым.");
        if(png){var width=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16,4));var height=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20,4));
            if(width==0||height==0||width>12000||height>12000||(ulong)width*height>40000000)throw new RuleException("Слишком большое разрешение изображения.");}
        var id=Ids.New();var photo=new Photo(id,actor,id+(png?".png":jpeg?".jpg":".webp"),type);
        if (config.GetValue<bool>("Photos:StoreInMongo"))
        {
            await store.SavePhotoAsync(photo, ct, bytes);
            return photo;
        }
        Directory.CreateDirectory(Root);var path=Path.Combine(Root,photo.FileName);await File.WriteAllBytesAsync(path,bytes,ct);
        try{await store.SavePhotoAsync(photo,ct);}catch{File.Delete(path);throw;}
        return photo;
    }
    public string PathOf(Photo p)=>Path.Combine(Root,p.FileName);
}
